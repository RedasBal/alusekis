import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';

import '../../core/router/routes.dart';
import '../../shared/widgets/app_scaffold.dart';
import '../../shared/widgets/async_state_view.dart';
import '../admin/admin_screen.dart';
import 'catalog_models.dart';
import 'merge_controller.dart';

String mergeSavedMessage(int movedPrices) => 'Sujungta. Perkelta kainų įrašų: $movedPrices.';

const String mergeConsequence =
    'Visi dublikato kainų įrašai ir su jais susiję pranešimai pereis išliekančiam objektui, '
    'o dublikatas bus archyvuotas. Sujungimo atšaukti negalėsite.';

/// Merges the opened duplicate into another store or product.
class MergeScreen extends StatelessWidget {
  const MergeScreen({super.key, required this.kind, required this.sourceId});

  final CatalogKind kind;
  final int sourceId;

  @override
  Widget build(BuildContext context) => AppScaffold(
        title: 'Sujungti dublikatą',
        body: AdminOnly(child: _Merge(merge: (kind: kind, sourceId: sourceId))),
      );
}

class _Merge extends ConsumerWidget {
  const _Merge({required this.merge});

  final MergeKey merge;

  Future<void> _continue(BuildContext context, WidgetRef ref) async {
    final controller = ref.read(mergeControllerProvider(merge).notifier);
    final messenger = ScaffoldMessenger.of(context);
    final router = GoRouter.of(context);

    final preview = await controller.preview();
    if (preview == null || !context.mounted) {
      return;
    }
    final confirmed = await showDialog<bool>(
      context: context,
      builder: (context) => _ConfirmDialog(kind: merge.kind, preview: preview),
    );
    if (confirmed == true && context.mounted && await controller.confirm(preview)) {
      messenger.showSnackBar(
        SnackBar(content: Text(mergeSavedMessage(preview.priceCount))),
      );
      router.go(Routes.adminList(merge.kind.name));
    }
  }

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final provider = mergeControllerProvider(merge);
    final state = ref.watch(provider);
    final controller = ref.read(provider.notifier);
    final theme = Theme.of(context);

    return AsyncStateView<CatalogItem>(
      state: state.source,
      onRetry: controller.load,
      builder: (context, source) => Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          Padding(
            padding: const EdgeInsets.all(16),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text('Dublikatas (bus archyvuotas)', style: theme.textTheme.labelMedium),
                Text(source.title, style: theme.textTheme.titleMedium),
                if (source.subtitle.isNotEmpty) Text(source.subtitle),
                const SizedBox(height: 16),
                TextField(
                  onChanged: controller.search,
                  decoration: InputDecoration(
                    labelText: 'Pasirinkite išliekantį: ${merge.kind.searchLabel.toLowerCase()}',
                    prefixIcon: const Icon(Icons.search),
                    border: const OutlineInputBorder(),
                  ),
                ),
              ],
            ),
          ),
          Expanded(
            child: AsyncStateView<CatalogPage>(
              state: state.candidates,
              emptyMessage: merge.kind.emptyMessage,
              builder: (context, page) => RadioGroup<int>(
                groupValue: state.targetId,
                onChanged: controller.choose,
                child: ListView(
                  children: [
                    for (final item in page.items) _candidate(source, item, state.busy),
                    if (page.total > page.items.length)
                      const Padding(
                        padding: EdgeInsets.all(16),
                        child: Text('Rodomi ne visi. Patikslinkite paiešką.'),
                      ),
                  ],
                ),
              ),
            ),
          ),
          if (state.failure != null)
            Padding(
              padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 8),
              child: Semantics(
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
            ),
          Padding(
            padding: const EdgeInsets.all(16),
            child: state.needsReload
                ? FilledButton.icon(
                    onPressed: controller.load,
                    icon: const Icon(Icons.refresh),
                    label: const Text('Atnaujinti'),
                  )
                : FilledButton(
                    onPressed: state.targetId == null || state.busy
                        ? null
                        : () => _continue(context, ref),
                    child: const Text('Tęsti'),
                  ),
          ),
        ],
      ),
    );
  }

  /// A product of another volume is listed but cannot be chosen, with the reason in words.
  Widget _candidate(CatalogItem source, CatalogItem item, bool busy) {
    final otherVolume = source.values['volumeMl'] != item.values['volumeMl'];
    final subtitle = [
      if (item.subtitle.isNotEmpty) item.subtitle,
      'Nr. ${item.id}',
      if (otherVolume) 'Kita talpa – sujungti negalima',
    ].join(' · ');
    return RadioListTile<int>(
      value: item.id,
      enabled: !otherVolume && !busy,
      title: Text(item.title),
      subtitle: Text(subtitle),
    );
  }
}

/// Names both objects, the number of prices that move and what happens.
class _ConfirmDialog extends StatelessWidget {
  const _ConfirmDialog({required this.kind, required this.preview});

  final CatalogKind kind;
  final MergePreview preview;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return AlertDialog(
      title: Text(kind == CatalogKind.stores ? 'Sujungti parduotuves?' : 'Sujungti produktus?'),
      scrollable: true,
      content: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text('Dublikatas (bus archyvuotas)', style: theme.textTheme.labelMedium),
          Text('${preview.sourceTitle} (Nr. ${preview.sourceId})', style: theme.textTheme.titleMedium),
          const SizedBox(height: 8),
          Text('Išliekantis', style: theme.textTheme.labelMedium),
          Text('${preview.targetTitle} (Nr. ${preview.targetId})', style: theme.textTheme.titleMedium),
          const SizedBox(height: 8),
          Text('Bus perkelta kainų įrašų: ${preview.priceCount}'),
          const SizedBox(height: 8),
          const Text(mergeConsequence),
        ],
      ),
      actions: [
        TextButton(
          onPressed: () => Navigator.of(context).pop(false),
          child: const Text('Atšaukti'),
        ),
        FilledButton(
          onPressed: () => Navigator.of(context).pop(true),
          child: const Text('Sujungti'),
        ),
      ],
    );
  }
}
