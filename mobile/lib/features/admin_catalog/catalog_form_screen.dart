import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';

import '../../core/api/view_state.dart';
import '../../core/router/routes.dart';
import '../../shared/widgets/app_scaffold.dart';
import '../../shared/widgets/async_state_view.dart';
import '../admin/admin_screen.dart';
import '../stores/store_models.dart';
import '../stores/store_repository.dart';
import 'catalog_form_controller.dart';
import 'catalog_models.dart';

const String catalogSavedMessage = 'Išsaugota.';
const String catalogArchivedMessage = 'Archyvuota.';
const String catalogReadOnlyMessage = 'Įrašas archyvuotas, jo redaguoti negalima.';
const String archiveConsequence =
    'Įrašas nebebus rodomas paieškoje ir sąrašuose, o naujų kainų jam pateikti nebus galima. '
    'Kainų istorija išliks. Atkurti iš archyvo negalėsite.';

/// Creates ([itemId] null) or edits one store or product.
class CatalogFormScreen extends StatelessWidget {
  const CatalogFormScreen({super.key, required this.kind, this.itemId});

  final CatalogKind kind;
  final int? itemId;

  @override
  Widget build(BuildContext context) => AppScaffold(
        title: itemId == null ? kind.newTitle : kind.editTitle,
        body: AdminOnly(child: _FormLoader(form: (kind: kind, id: itemId))),
      );
}

class _FormLoader extends ConsumerWidget {
  const _FormLoader({required this.form});

  final CatalogFormKey form;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final provider = catalogFormControllerProvider(form);
    final state = ref.watch(provider);

    final ViewState<CatalogFormState> view = state.loading
        ? const ViewLoading()
        : state.loadError != null
            ? ViewError(state.loadError!)
            : ViewSuccess(state);

    return AsyncStateView<CatalogFormState>(
      state: view,
      onRetry: ref.read(provider.notifier).load,
      builder: (context, state) =>
          _Fields(key: ValueKey(state.generation), form: form, state: state),
    );
  }
}

class _Fields extends ConsumerStatefulWidget {
  const _Fields({super.key, required this.form, required this.state});

  final CatalogFormKey form;
  final CatalogFormState state;

  @override
  ConsumerState<_Fields> createState() => _FieldsState();
}

class _FieldsState extends ConsumerState<_Fields> {
  late final Map<String, TextEditingController> _values = {
    for (final field in widget.form.kind.fields)
      field.key: TextEditingController(text: widget.state.item?.values[field.key] ?? ''),
  };

  @override
  void dispose() {
    for (final controller in _values.values) {
      controller.dispose();
    }
    super.dispose();
  }

  CatalogFormController get _controller =>
      ref.read(catalogFormControllerProvider(widget.form).notifier);

  Future<void> _save() => _finish(
        _controller.save({for (final e in _values.entries) e.key: e.value.text}),
        catalogSavedMessage,
      );

  Future<void> _archive(CatalogItem item) async {
    final confirmed = await showDialog<bool>(
      context: context,
      builder: (context) => AlertDialog(
        title: Text(widget.form.kind.archiveQuestion),
        scrollable: true,
        content: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(item.title, style: Theme.of(context).textTheme.titleMedium),
            if (item.subtitle.isNotEmpty) Text(item.subtitle),
            const SizedBox(height: 8),
            const Text(archiveConsequence),
          ],
        ),
        actions: [
          TextButton(
            onPressed: () => Navigator.of(context).pop(false),
            child: const Text('Atšaukti'),
          ),
          FilledButton(
            onPressed: () => Navigator.of(context).pop(true),
            child: const Text('Archyvuoti'),
          ),
        ],
      ),
    );
    if (confirmed == true && mounted) {
      await _finish(_controller.archive(), catalogArchivedMessage);
    }
  }

  /// On success says so and returns to the list.
  Future<void> _finish(Future<bool> request, String message) async {
    final messenger = ScaffoldMessenger.of(context);
    final router = GoRouter.of(context);
    if (await request) {
      messenger.showSnackBar(SnackBar(content: Text(message)));
      router.pop();
    }
  }

  @override
  Widget build(BuildContext context) {
    final state = widget.state;
    final item = state.item;
    final readOnly = item?.archived ?? false;
    final enabled = !readOnly && !state.submitting;
    final theme = Theme.of(context);

    return SingleChildScrollView(
      padding: const EdgeInsets.all(16),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Text(
            readOnly ? catalogReadOnlyMessage : 'Laukai, pažymėti *, yra privalomi.',
            style: theme.textTheme.bodyMedium,
          ),
          const SizedBox(height: 16),
          for (final field in widget.form.kind.fields) ...[
            _field(field, enabled, state.fieldErrors[field.key]),
            const SizedBox(height: 16),
          ],
          if (state.failure != null) ...[
            Semantics(
              liveRegion: true,
              child: Row(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Icon(Icons.error_outline, color: theme.colorScheme.error),
                  const SizedBox(width: 8),
                  Expanded(
                    child: Text(state.failure!, style: TextStyle(color: theme.colorScheme.error)),
                  ),
                ],
              ),
            ),
            const SizedBox(height: 16),
          ],
          if (state.needsReload)
            FilledButton.icon(
              onPressed: _controller.load,
              icon: const Icon(Icons.refresh),
              label: const Text('Atnaujinti'),
            )
          else if (!readOnly) ...[
            FilledButton(
              onPressed: state.submitting ? null : _save,
              child: const Text('Išsaugoti'),
            ),
            if (item != null) ...[
              const SizedBox(height: 8),
              OutlinedButton.icon(
                onPressed: state.submitting ? null : () => _archive(item),
                icon: const Icon(Icons.archive_outlined),
                label: const Text('Archyvuoti'),
              ),
            ],
          ],
          // An archived duplicate can be merged too: its history needs a home.
          if (item != null && !state.needsReload) ...[
            const SizedBox(height: 8),
            TextButton.icon(
              onPressed: state.submitting
                  ? null
                  : () => context.push(Routes.adminMerge(widget.form.kind.name, item.id)),
              icon: const Icon(Icons.merge),
              label: const Text('Sujungti kaip dublikatą'),
            ),
          ],
        ],
      ),
    );
  }

  Widget _field(CatalogField field, bool enabled, String? error) {
    final label = field.required ? '${field.label} *' : '${field.label} (neprivalomas)';
    final controller = _values[field.key]!;

    if (field.type == CatalogFieldType.city) {
      final cities = ref.watch(citiesProvider);
      return cities.when(
        loading: () => const LinearProgressIndicator(),
        error: (_, _) => OutlinedButton.icon(
          onPressed: () => ref.invalidate(citiesProvider),
          icon: const Icon(Icons.refresh),
          label: const Text('Nepavyko įkelti miestų. Bandyti dar kartą'),
        ),
        data: (List<City> items) => DropdownMenu<int>(
          label: Text(label),
          errorText: error,
          enabled: enabled,
          expandedInsets: EdgeInsets.zero,
          requestFocusOnTap: false,
          initialSelection: int.tryParse(controller.text),
          dropdownMenuEntries: [
            for (final city in items) DropdownMenuEntry(value: city.id, label: city.name),
          ],
          onSelected: (id) {
            controller.text = id?.toString() ?? '';
            _controller.onEdited(field.key);
          },
        ),
      );
    }

    return TextField(
      key: ValueKey('field-${field.key}'),
      controller: controller,
      enabled: enabled,
      keyboardType: switch (field.type) {
        CatalogFieldType.decimal =>
          const TextInputType.numberWithOptions(decimal: true, signed: true),
        CatalogFieldType.integer => TextInputType.number,
        _ => TextInputType.text,
      },
      onChanged: (_) => _controller.onEdited(field.key),
      decoration: InputDecoration(
        labelText: label,
        errorText: error,
        errorMaxLines: 3,
        border: const OutlineInputBorder(),
      ),
    );
  }
}
