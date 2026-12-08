import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';

import '../../core/router/routes.dart';
import '../../shared/widgets/app_scaffold.dart';
import '../../shared/widgets/async_state_view.dart';
import '../admin/admin_screen.dart';
import 'catalog_list_controller.dart';
import 'catalog_models.dart';

/// Stores or products: search, add and open one for editing.
class CatalogListScreen extends StatelessWidget {
  const CatalogListScreen({super.key, required this.kind});

  final CatalogKind kind;

  @override
  Widget build(BuildContext context) => AppScaffold(
        title: kind.title,
        body: AdminOnly(child: _CatalogList(kind: kind)),
      );
}

class _CatalogList extends ConsumerWidget {
  const _CatalogList({required this.kind});

  final CatalogKind kind;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final provider = catalogListControllerProvider(kind);
    final state = ref.watch(provider);
    final controller = ref.read(provider.notifier);

    return Column(
      children: [
        Padding(
          padding: const EdgeInsets.fromLTRB(16, 8, 16, 0),
          child: TextField(
            onChanged: controller.search,
            textInputAction: TextInputAction.search,
            decoration: InputDecoration(
              labelText: kind.searchLabel,
              prefixIcon: const Icon(Icons.search),
              border: const OutlineInputBorder(),
            ),
          ),
        ),
        SwitchListTile(
          title: const Text('Rodyti archyvuotus'),
          value: state.includeArchived,
          onChanged: controller.setIncludeArchived,
        ),
        Padding(
          padding: const EdgeInsets.symmetric(horizontal: 16),
          child: SizedBox(
            width: double.infinity,
            child: FilledButton.icon(
              onPressed: () => context.push(Routes.adminNewItem(kind.name)),
              icon: const Icon(Icons.add),
              label: Text(kind.addLabel),
            ),
          ),
        ),
        Expanded(
          child: AsyncStateView<CatalogPage>(
            state: state.view,
            onRetry: controller.load,
            emptyMessage: kind.emptyMessage,
            builder: (context, page) => ListView(
              children: [
                for (final item in page.items)
                  ListTile(
                    title: Text(item.title),
                    subtitle: _subtitle(item),
                    trailing: const Icon(Icons.chevron_right),
                    onTap: () => context.push(Routes.adminItem(kind.name, item.id)),
                  ),
                if (state.moreError != null)
                  Padding(
                    padding: const EdgeInsets.all(16),
                    child: Text(state.moreError!, textAlign: TextAlign.center),
                  ),
                if (page.items.length < page.total)
                  Center(
                    child: Padding(
                      padding: const EdgeInsets.all(8),
                      child: OutlinedButton(
                        onPressed: state.loadingMore ? null : controller.loadMore,
                        child: const Text('Rodyti daugiau'),
                      ),
                    ),
                  ),
              ],
            ),
          ),
        ),
      ],
    );
  }

  /// "Archyvuota" is written out, not only shown by colour.
  Widget? _subtitle(CatalogItem item) {
    final text = [if (item.subtitle.isNotEmpty) item.subtitle, if (item.archived) 'Archyvuota']
        .join(' · ');
    return text.isEmpty ? null : Text(text);
  }
}
