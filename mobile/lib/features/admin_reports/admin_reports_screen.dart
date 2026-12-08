import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';

import '../../core/router/routes.dart';
import '../../core/utils/date_format.dart';
import '../../core/utils/price_format.dart';
import '../../shared/widgets/app_scaffold.dart';
import '../../shared/widgets/async_state_view.dart';
import '../admin/admin_screen.dart';
import 'admin_report_models.dart';
import 'admin_reports_controller.dart';

/// "Pranešimai": the reports, filtered by state.
class AdminReportsScreen extends StatelessWidget {
  const AdminReportsScreen({super.key});

  @override
  Widget build(BuildContext context) => const AppScaffold(
        title: 'Pranešimai',
        body: AdminOnly(child: _ReportList()),
      );
}

class _ReportList extends ConsumerWidget {
  const _ReportList();

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final state = ref.watch(adminReportsControllerProvider);
    final controller = ref.read(adminReportsControllerProvider.notifier);

    return Column(
      children: [
        Padding(
          padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 8),
          child: Wrap(
            spacing: 8,
            children: [
              for (final status in ReviewStatus.values)
                ChoiceChip(
                  label: Text(status.label),
                  selected: state.filter == status,
                  onSelected: (_) => controller.setFilter(status),
                ),
            ],
          ),
        ),
        Expanded(
          child: AsyncStateView<AdminReportPage>(
            state: state.view,
            onRetry: controller.load,
            emptyMessage: state.filter.emptyMessage,
            builder: (context, page) => ListView(
              children: [
                for (final report in page.items) _ReportRow(report: report),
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
}

class _ReportRow extends StatelessWidget {
  const _ReportRow({required this.report});

  final AdminReport report;

  @override
  Widget build(BuildContext context) => ListTile(
        title: Text('${report.productName}, ${report.volumeMl} ml'),
        subtitle: Text(
          '${report.storeName} · ${formatPrice(report.priceCents)}\n'
          '${report.reason.label} · ${formatDateTime(report.submittedAt)}',
        ),
        isThreeLine: true,
        trailing: const Icon(Icons.chevron_right),
        onTap: () => context.push(Routes.adminReport(report.id)),
      );
}
