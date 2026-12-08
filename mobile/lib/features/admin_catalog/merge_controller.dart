import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_error.dart';
import '../../core/api/api_error_messages_lt.dart';
import '../../core/api/view_state.dart';
import '../../core/utils/debouncer.dart';
import '../stores/stores_controller.dart';
import 'catalog_list_controller.dart';
import 'catalog_models.dart';
import 'catalog_repository.dart';

/// Failures worded for merging: what went wrong and what to do about it.
const String mergeChangedMessage =
    'Nesujungta: vienas iš objektų ką tik pakeistas. Atnaujinkite ir pasirinkite iš naujo.';
const String mergeAlreadyMessage =
    'Nesujungta: šis dublikatas jau sujungtas su kitu objektu. Grįžkite į sąrašą.';
const String mergeVolumeMessage =
    'Nesujungta: skirtingos talpos produktai nesujungiami. Pasirinkite tos pačios talpos produktą.';
const String mergeTargetArchivedMessage =
    'Nesujungta: pasirinktas išliekantis objektas archyvuotas. Atnaujinkite ir pasirinkite kitą.';
const String mergeUnknownMessage =
    'Negautas serverio atsakymas, todėl neaišku, ar sujungta. Atnaujinkite ir patikrinkite.';
const String mergeForbiddenMessage =
    'Nesujungta: ši paskyra neturi administratoriaus teisių. Prisijunkite administratoriaus paskyra.';
const String mergeGoneMessage = 'Nesujungta: vieno iš objektų nebėra. Atnaujinkite ir pasirinkite.';

/// The duplicate being merged away.
typedef MergeKey = ({CatalogKind kind, int sourceId});

class MergeState {
  const MergeState({
    this.source = const ViewLoading<CatalogItem>(),
    this.candidates = const ViewLoading<CatalogPage>(),
    this.targetId,
    this.busy = false,
    this.failure,
    this.needsReload = false,
  });

  final ViewState<CatalogItem> source;
  final ViewState<CatalogPage> candidates;

  /// The object that stays, once chosen.
  final int? targetId;

  /// Asking for the preview or merging.
  final bool busy;
  final String? failure;
  final bool needsReload;

  MergeState copy({
    ViewState<CatalogItem>? source,
    ViewState<CatalogPage>? candidates,
    int? targetId,
    bool clearTarget = false,
    bool busy = false,
    String? failure,
    bool needsReload = false,
  }) =>
      MergeState(
        source: source ?? this.source,
        candidates: candidates ?? this.candidates,
        targetId: clearTarget ? null : targetId ?? this.targetId,
        busy: busy,
        failure: failure,
        needsReload: needsReload,
      );
}

class MergeController extends Notifier<MergeState> {
  MergeController(this.merge);

  final MergeKey merge;

  final Debouncer _debouncer = Debouncer(CatalogListController.searchDelay);
  String _query = '';
  int _ticket = 0;

  @override
  MergeState build() {
    ref.onDispose(_debouncer.cancel);
    Future<void>.microtask(load);
    return const MergeState();
  }

  /// First load and "Atnaujinti": the duplicate and the possible targets.
  Future<void> load() async {
    state = const MergeState();
    try {
      final source = await ref.read(catalogRepositoryProvider).get(merge.kind, merge.sourceId);
      if (!ref.mounted) {
        return;
      }
      state = state.copy(source: ViewSuccess(source));
    } on ApiException catch (e) {
      if (ref.mounted) {
        state = state.copy(source: ViewError(e.userMessage));
      }
      return;
    }
    await _search();
  }

  void search(String raw) {
    _debouncer.run(() {
      _query = raw.trim();
      state = state.copy(clearTarget: true);
      _search();
    });
  }

  void choose(int? targetId) => state = state.copy(targetId: targetId);

  /// What the confirmation dialog shows; null after showing why there is none.
  Future<MergePreview?> preview() async {
    final target = state.targetId;
    if (target == null || state.busy) {
      return null;
    }
    state = state.copy(busy: true);
    try {
      final preview = await ref
          .read(catalogRepositoryProvider)
          .mergePreview(merge.kind, merge.sourceId, target);
      if (ref.mounted) {
        state = state.copy();
      }
      return preview;
    } on ApiException catch (e) {
      if (ref.mounted) {
        state = _failureFor(e.error, sent: false);
      }
      return null;
    }
  }

  /// Merges what the administrator confirmed. True once the server has done it.
  Future<bool> confirm(MergePreview preview) async {
    if (state.busy) {
      return false;
    }
    state = state.copy(busy: true);
    try {
      await ref.read(catalogRepositoryProvider).merge(merge.kind, preview);
      if (ref.mounted) {
        state = state.copy();
        ref.read(catalogListControllerProvider(merge.kind).notifier).load();
        ref.read(storesControllerProvider.notifier).reload(); // public prices changed
      }
      return true;
    } on ApiException catch (e) {
      if (ref.mounted) {
        state = _failureFor(e.error, sent: true);
      }
      return false;
    }
  }

  Future<void> _search() async {
    final ticket = ++_ticket;
    state = state.copy(candidates: const ViewLoading<CatalogPage>());
    ViewState<CatalogPage> candidates;
    try {
      final page = await ref
          .read(catalogRepositoryProvider)
          .list(merge.kind, query: _query, includeArchived: false);
      final others = page.items.where((i) => i.id != merge.sourceId).toList();
      candidates = others.isEmpty
          ? const ViewEmpty<CatalogPage>()
          : ViewSuccess(CatalogPage(items: others, total: page.total - (page.items.length - others.length)));
    } on ApiException catch (e) {
      candidates = ViewError(e.userMessage);
    } catch (_) {
      candidates = const ViewError<CatalogPage>(messageForUnknown);
    }
    if (ref.mounted && ticket == _ticket) {
      state = state.copy(candidates: candidates);
    }
  }

  /// [sent] is true when the merge itself was sent, so its outcome may be unknown.
  MergeState _failureFor(ApiError error, {required bool sent}) {
    final status = error.statusCode ?? 0;
    final noAnswer = error.kind != ApiErrorKind.server || status >= 500;
    if (noAnswer) {
      return state.copy(
        failure: sent ? mergeUnknownMessage : error.userMessage,
        needsReload: sent,
      );
    }
    final message = switch (error.code) {
      'version_conflict' => mergeChangedMessage,
      'already_merged' => mergeAlreadyMessage,
      'merge_volume_mismatch' => mergeVolumeMessage,
      'store_archived' || 'product_archived' => mergeTargetArchivedMessage,
      'forbidden' => mergeForbiddenMessage,
      'not_found' => mergeGoneMessage,
      _ => error.userMessage,
    };
    return state.copy(failure: message, needsReload: status == 409 || status == 404);
  }

}

final mergeControllerProvider =
    NotifierProvider.autoDispose.family<MergeController, MergeState, MergeKey>(MergeController.new);
