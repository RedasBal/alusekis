import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';

import '../../core/auth/auth_controller.dart';
import '../../core/router/routes.dart';
import '../../shared/widgets/app_scaffold.dart';
import '../../shared/widgets/placeholder_body.dart';
import '../admin_catalog/catalog_models.dart';

/// Shown instead of an administrator screen to anyone else.
const String adminOnlyMessage =
    'Šis skyrius skirtas tik administratoriui. Prisijunkite administratoriaus paskyra.';

/// "Administravimas": the entry to the catalog and the reports.
class AdminScreen extends StatelessWidget {
  const AdminScreen({super.key});

  @override
  Widget build(BuildContext context) {
    return AppScaffold(
      title: 'Administravimas',
      body: AdminOnly(
        child: ListView(
          children: [
            ListTile(
              minTileHeight: 56,
              leading: const Icon(Icons.inventory_2_outlined),
              title: const Text('Katalogas'),
              trailing: const Icon(Icons.chevron_right),
              onTap: () => context.push(Routes.adminCatalog),
            ),
            ListTile(
              minTileHeight: 56,
              leading: const Icon(Icons.flag_outlined),
              title: const Text('Pranešimai'),
              trailing: const Icon(Icons.chevron_right),
              onTap: () => context.push(Routes.adminReports),
            ),
          ],
        ),
      ),
    );
  }
}

/// "Katalogas": stores and products.
class AdminCatalogScreen extends StatelessWidget {
  const AdminCatalogScreen({super.key});

  @override
  Widget build(BuildContext context) => AppScaffold(
        title: 'Katalogas',
        body: AdminOnly(
          child: ListView(
            children: [
              for (final kind in CatalogKind.values)
                ListTile(
                  minTileHeight: 56,
                  leading: Icon(
                    kind == CatalogKind.stores
                        ? Icons.storefront_outlined
                        : Icons.local_drink_outlined,
                  ),
                  title: Text(kind.title),
                  trailing: const Icon(Icons.chevron_right),
                  onTap: () => context.push(Routes.adminList(kind.name)),
                ),
            ],
          ),
        ),
      );
}

/// Hides [child] as soon as the account is not an administrator (e.g. after
/// sign-out). This is not the protection of the data; the server is.
class AdminOnly extends ConsumerWidget {
  const AdminOnly({super.key, required this.child});

  final Widget child;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final user = ref.watch(authControllerProvider).user;
    return user != null && user.isAdmin
        ? child
        : const PlaceholderBody(icon: Icons.lock_outline, text: adminOnlyMessage);
  }
}
