import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_error.dart';
import '../stores/stores_controller.dart';
import 'catalog_list_controller.dart';
import 'catalog_models.dart';
import 'catalog_repository.dart';

/// Failures worded for the form: what went wrong and what to do about it.
const String catalogConflictMessage =
    'Neišsaugota: įrašas jau pakeistas arba archyvuotas. '
    'Atnaujinkite – formoje bus rodomi dabartiniai duomenys.';
const String catalogUnknownEditMessage =
    'Negautas serverio atsakymas, todėl neaišku, ar pakeitimas išsaugotas. '
    'Atnaujinkite ir patikrinkite.';
const String catalogUnknownCreateMessage =
    'Negautas serverio atsakymas. Bandykite dar kartą – antras toks pats įrašas nebus sukurtas.';
const String catalogForbiddenMessage =
    'Neišsaugota: ši paskyra neturi administratoriaus teisių. '
    'Prisijunkite administratoriaus paskyra.';
const String catalogGoneMessage = 'Neišsaugota: šio įrašo nebėra. Grįžkite į sąrašą.';

/// Which form: a new entry when [id] is null.
typedef CatalogFormKey = ({CatalogKind kind, int? id});

class CatalogFormState {
  const CatalogFormState({
    this.loading = false,
    this.loadError,
    this.item,
    this.generation = 0,
    this.submitting = false,
    this.fieldErrors = const {},
    this.failure,
    this.needsReload = false,
  });

  final bool loading;
  final String? loadError;

  /// Null for a new entry.
  final CatalogItem? item;

  /// Changes when the entry is (re)loaded, so the fields are filled again.
  final int generation;
  final bool submitting;
  final Map<String, String> fieldErrors;
  final String? failure;

  /// What the form shows may be outdated: only "Atnaujinti" is offered.
  final bool needsReload;

  CatalogFormState _with({
    bool submitting = false,
    Map<String, String> fieldErrors = const {},
    String? failure,
    bool needsReload = false,
  }) =>
      CatalogFormState(
        item: item,
        generation: generation,
        submitting: submitting,
        fieldErrors: fieldErrors,
        failure: failure,
        needsReload: needsReload,
      );
}

class CatalogFormController extends Notifier<CatalogFormState> {
  CatalogFormController(this.form);

  final CatalogFormKey form;

  int _generation = 0;

  @override
  CatalogFormState build() {
    if (form.id == null) {
      return const CatalogFormState();
    }
    Future<void>.microtask(load);
    return const CatalogFormState(loading: true);
  }

  /// First load, "Bandyti dar kartą" and "Atnaujinti".
  Future<void> load() async {
    state = const CatalogFormState(loading: true);
    try {
      final item = await ref.read(catalogRepositoryProvider).get(form.kind, form.id!);
      if (ref.mounted) {
        state = CatalogFormState(item: item, generation: ++_generation);
      }
    } on ApiException catch (e) {
      if (ref.mounted) {
        state = CatalogFormState(loadError: e.userMessage);
      }
    }
  }

  /// The user changed [key]: its old message no longer applies.
  void onEdited(String key) {
    if (state.fieldErrors.containsKey(key)) {
      state = state._with(
        fieldErrors: {...state.fieldErrors}..remove(key),
        failure: state.failure,
        needsReload: state.needsReload,
      );
    }
  }

  /// Checks every field and saves. Returns true once the server has stored it.
  Future<bool> save(Map<String, String> raw) async {
    if (state.submitting) {
      return false;
    }
    final values = <String, Object>{};
    final errors = <String, String>{};
    for (final field in form.kind.fields) {
      final value = field.parse(raw[field.key] ?? '');
      if (value == null) {
        errors[field.key] = field.invalidMessage;
      } else {
        values[field.key] = value;
      }
    }
    if (errors.isNotEmpty) {
      state = state._with(fieldErrors: errors);
      return false;
    }

    final repository = ref.read(catalogRepositoryProvider);
    final item = state.item;
    return _send(
      () => item == null
          ? repository.create(form.kind, values)
          : repository.update(form.kind, item.id, values, item.version),
    );
  }

  /// Archives the loaded entry, after the user confirmed it.
  Future<bool> archive() async {
    final item = state.item;
    if (item == null || state.submitting) {
      return false;
    }
    return _send(
      () => ref.read(catalogRepositoryProvider).archive(form.kind, item.id, item.version),
    );
  }

  Future<bool> _send(Future<CatalogItem> Function() request) async {
    state = state._with(submitting: true);
    try {
      await request();
      if (ref.mounted) {
        state = state._with();
        _refreshLists();
      }
      return true;
    } on ApiException catch (e) {
      if (ref.mounted) {
        state = _failureFor(e.error);
      }
      return false;
    }
  }

  CatalogFormState _failureFor(ApiError error) {
    final status = error.statusCode ?? 0;
    final editing = form.id != null;

    final field = form.kind.fields.where((f) => f.errorCode == error.code).firstOrNull;
    if (field != null) {
      return state._with(fieldErrors: {field.key: field.invalidMessage});
    }
    if (error.code == 'store_exists' || error.code == 'product_exists') {
      return state._with(fieldErrors: {'name': form.kind.existsMessage});
    }

    final unknownOutcome = error.kind == ApiErrorKind.network ||
        error.kind == ApiErrorKind.timeout ||
        error.kind == ApiErrorKind.unknown ||
        status >= 500;
    if (unknownOutcome) {
      return state._with(
        failure: editing ? catalogUnknownEditMessage : catalogUnknownCreateMessage,
        needsReload: editing,
      );
    }
    return state._with(
      failure: switch (status) {
        403 => catalogForbiddenMessage,
        404 => catalogGoneMessage,
        409 => catalogConflictMessage,
        _ => error.userMessage,
      },
      needsReload: status == 409,
    );
  }

  void _refreshLists() {
    // The list stays open under the form (it is the parent route).
    ref.read(catalogListControllerProvider(form.kind).notifier).load();
    if (form.kind == CatalogKind.stores) {
      ref.read(storesControllerProvider.notifier).reload(); // the public "Parduotuvės" tab
    }
  }
}

final catalogFormControllerProvider = NotifierProvider.autoDispose
    .family<CatalogFormController, CatalogFormState, CatalogFormKey>(CatalogFormController.new);
