import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:material_ui/material_ui.dart';

import '../../core/utils/date_format.dart';
import '../../core/utils/price_format.dart';
import '../../shared/widgets/app_scaffold.dart';
import '../../shared/widgets/async_state_view.dart';
import '../admin/admin_screen.dart';
import 'admin_report_controller.dart';
import 'admin_report_models.dart';

const String decisionSavedMessage = 'Sprendimas išsaugotas.';
const String confirmConsequence =
    'Kaina bus pažymėta klaidinga ir neberodoma naujausiose kainose, palyginime ir istorijoje. '
    'Įrašas nebus ištrintas. Sprendimo pakeisti nebus galima.';
const String rejectConsequence =
    'Kaina liks rodoma kaip anksčiau. Sprendimo pakeisti nebus galima.';

/// One report: what was reported and, while it is new, the decision.
class AdminReportScreen extends StatelessWidget {
  const AdminReportScreen({super.key, required this.reportId});

  final int reportId;

  @override
  Widget build(BuildContext context) => AppScaffold(
        title: 'Pranešimas',
        body: AdminOnly(child: _ReportDetail(reportId: reportId)),
      );
}

class _ReportDetail extends ConsumerStatefulWidget {
  const _ReportDetail({required this.reportId});

  final int reportId;

  @override
  ConsumerState<_ReportDetail> createState() => _ReportDetailState();
}

class _ReportDetailState extends ConsumerState<_ReportDetail> {
  // Kept here, so the text survives "Atnaujinti".
  final _comment = TextEditingController();

  @override
  void dispose() {
    _comment.dispose();
    super.dispose();
  }

  Future<void> _decide(AdminReport report, ReviewStatus status) async {
    final controller = ref.read(adminReportControllerProvider(widget.reportId).notifier);
    final comment = controller.checkComment(_comment.text);
    if (comment == null) {
      return;
    }
    final confirmed = await showDialog<bool>(
      context: context,
      builder: (context) => _DecisionDialog(report: report, status: status),
    );
    if (confirmed != true || !mounted) {
      return;
    }
    final messenger = ScaffoldMessenger.of(context);
    if (await controller.decide(status, comment)) {
      messenger.showSnackBar(const SnackBar(content: Text(decisionSavedMessage)));
    }
  }

  @override
  Widget build(BuildContext context) {
    final provider = adminReportControllerProvider(widget.reportId);
    final state = ref.watch(provider);
    final controller = ref.read(provider.notifier);
    final theme = Theme.of(context);

    return AsyncStateView<AdminReport>(
      state: state.view,
      onRetry: controller.load,
      builder: (context, report) {
        final decision = report.decision;
        final open = report.status == ReviewStatus.fresh;
        return ListView(
          padding: const EdgeInsets.all(16),
          children: [
            _Field('Būsena', report.status.label),
            _Field('Produktas', report.productName),
            _Field('Talpa', '${report.volumeMl} ml'),
            _Field('Parduotuvė', '${report.storeName}, ${report.storeAddress}'),
            _Field('Kaina', formatPrice(report.priceCents)),
            _Field('Kaina patikrinta', formatDateTime(report.observedAt)),
            if (report.priceMarkedWrong) const _Field('Kainos būsena', 'Pažymėta klaidinga'),
            _Field('Priežastis', report.reason.label),
            _Field('Komentaras', report.comment ?? 'Nėra'),
            _Field('Pateikta', formatDateTime(report.submittedAt)),
            if (decision != null) ...[
              const Divider(),
              _Field('Sprendimas', decision.status.label),
              _Field('Sprendimo komentaras', decision.comment),
              _Field('Nuspręsta', formatDateTime(decision.decidedAt)),
            ],
            if (open) ...[
              const SizedBox(height: 8),
              TextField(
                controller: _comment,
                enabled: !state.submitting,
                minLines: 3,
                maxLines: 6,
                maxLength: maxDecisionCommentLength,
                // Longer text can be pasted; the form then explains the limit.
                maxLengthEnforcement: MaxLengthEnforcement.none,
                textCapitalization: TextCapitalization.sentences,
                onChanged: (_) => controller.onEdited(),
                decoration: InputDecoration(
                  labelText: 'Sprendimo komentaras *',
                  errorText: state.commentError,
                  errorMaxLines: 2,
                  alignLabelWithHint: true,
                  border: const OutlineInputBorder(),
                ),
              ),
            ],
            if (state.failure != null) ...[
              const SizedBox(height: 8),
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
            ],
            if (state.needsReload) ...[
              const SizedBox(height: 8),
              FilledButton.icon(
                onPressed: controller.load,
                icon: const Icon(Icons.refresh),
                label: const Text('Atnaujinti'),
              ),
            ] else if (open) ...[
              const SizedBox(height: 16),
              Row(
                children: [
                  Expanded(
                    child: OutlinedButton(
                      onPressed: state.submitting
                          ? null
                          : () => _decide(report, ReviewStatus.rejected),
                      child: const Text('Atmesti'),
                    ),
                  ),
                  const SizedBox(width: 12),
                  Expanded(
                    child: FilledButton(
                      onPressed: state.submitting
                          ? null
                          : () => _decide(report, ReviewStatus.confirmed),
                      child: const Text('Patvirtinti'),
                    ),
                  ),
                ],
              ),
            ],
          ],
        );
      },
    );
  }
}

/// Says what is being decided and what will happen, before anything is sent.
class _DecisionDialog extends StatelessWidget {
  const _DecisionDialog({required this.report, required this.status});

  final AdminReport report;
  final ReviewStatus status;

  @override
  Widget build(BuildContext context) {
    final confirm = status == ReviewStatus.confirmed;
    return AlertDialog(
      title: Text(confirm ? 'Patvirtinti pranešimą?' : 'Atmesti pranešimą?'),
      scrollable: true,
      content: Column(
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(
            '${report.productName}, ${report.volumeMl} ml · ${report.storeName} · '
            '${formatPrice(report.priceCents)}',
            style: Theme.of(context).textTheme.titleMedium,
          ),
          const SizedBox(height: 8),
          Text(confirm ? confirmConsequence : rejectConsequence),
        ],
      ),
      actions: [
        TextButton(
          onPressed: () => Navigator.of(context).pop(false),
          child: const Text('Atšaukti'),
        ),
        FilledButton(
          onPressed: () => Navigator.of(context).pop(true),
          child: Text(confirm ? 'Patvirtinti' : 'Atmesti'),
        ),
      ],
    );
  }
}

class _Field extends StatelessWidget {
  const _Field(this.label, this.value);

  final String label;
  final String value;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Padding(
      padding: const EdgeInsets.only(bottom: 8),
      child: MergeSemantics(
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(label, style: theme.textTheme.labelMedium),
            Text(value, style: theme.textTheme.bodyLarge),
          ],
        ),
      ),
    );
  }
}
