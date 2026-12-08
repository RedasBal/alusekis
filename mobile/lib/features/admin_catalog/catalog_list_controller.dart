import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_error.dart';
import '../../core/api/api_error_messages_lt.dart';
import '../../core/api/view_state.dart';
import '../../core/utils/debouncer.dart';
import 'catalog_models.dart';
import 'catalog_repository.dart';

class CatalogListState {
  const CatalogListState({
    this.query = '',
    this.includeArchived = false,
    this.view = const ViewLoading<CatalogPage>(),
    this.loadingMore = false,
    this.moreError,
  });

  final String query;
  final bool includeArchived;
  final ViewState<CatalogPage> view;
  final bool loadingMore;

  /// "Rodyti daugiau" failed; the already shown rows stay.
  final String? moreError;
}

/// The searchable list of stores or products.
class CatalogListController extends Notifier<CatalogListState> {
  CatalogListController(this.kind);

  static const Duration searchDelay = Duration(milliseconds: 300);

  final CatalogKind kind;

  final Debouncer _debouncer = Debouncer(searchDelay);
  int _ticket = 0;
  int _page = 1;

  @override
  CatalogListState build() {
    ref.onDispose(_debouncer.cancel);
    Future<void>.microtask(load);
    return const CatalogListState();
  }

  /// First page: on opening, on retry and after a change.
  Future<void> load() async {
    final ticket = ++_ticket;
    final query = state.query;
    final archived = state.includeArchived;
    state = CatalogListState(query: query, includeArchived: archived);

    ViewState<CatalogPage> view;
    try {
      final page = await ref
          .read(catalogRepositoryProvider)
          .list(kind, query: query, includeArchived: archived);
      view = page.items.isEmpty ? const ViewEmpty<CatalogPage>() : ViewSuccess(page);
    } on ApiException catch (e) {
      view = ViewError(e.userMessage);
    } catch (_) {
      view = const ViewError<CatalogPage>(messageForUnknown);
    }

    // A newer search started meanwhile: this answer is stale.
    if (ref.mounted && ticket == _ticket) {
      _page = 1;
      state = CatalogListState(query: query, includeArchived: archived, view: view);
    }
  }

  void search(String raw) {
    _debouncer.run(() {
      final query = raw.trim();
      if (query != state.query) {
        state = CatalogListState(query: query, includeArchived: state.includeArchived);
        load();
      }
    });
  }

  void setIncludeArchived(bool value) {
    state = CatalogListState(query: state.query, includeArchived: value);
    load();
  }

  Future<void> loadMore() async {
    final view = state.view;
    if (view is! ViewSuccess<CatalogPage> || state.loadingMore) {
      return;
    }
    final ticket = _ticket;
    final query = state.query;
    final archived = state.includeArchived;
    CatalogListState next(ViewState<CatalogPage> view, {bool busy = false, String? error}) =>
        CatalogListState(
          query: query,
          includeArchived: archived,
          view: view,
          loadingMore: busy,
          moreError: error,
        );
    state = next(view, busy: true);

    try {
      final page = await ref
          .read(catalogRepositoryProvider)
          .list(kind, query: query, includeArchived: archived, page: _page + 1);
      if (!ref.mounted || ticket != _ticket) {
        return;
      }
      _page++;
      final known = {for (final item in view.data.items) item.id};
      state = next(
        ViewSuccess(
          CatalogPage(
            items: [...view.data.items, ...page.items.where((i) => !known.contains(i.id))],
            total: page.total,
          ),
        ),
      );
    } on ApiException catch (e) {
      if (ref.mounted && ticket == _ticket) {
        state = next(view, error: e.userMessage);
      }
    }
  }
}

final catalogListControllerProvider = NotifierProvider.autoDispose
    .family<CatalogListController, CatalogListState, CatalogKind>(CatalogListController.new);
