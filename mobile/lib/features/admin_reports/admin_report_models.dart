import '../../core/utils/date_format.dart';
import '../report/report_models.dart';

/// Longest decision comment the server accepts, in characters.
const int maxDecisionCommentLength = 500;

/// State of a report. [apiName] is what the server expects.
enum ReviewStatus {
  fresh('New', 'Naujas', 'Naujų pranešimų nėra.'),
  confirmed('Confirmed', 'Patvirtintas', 'Patvirtintų pranešimų nėra.'),
  rejected('Rejected', 'Atmestas', 'Atmestų pranešimų nėra.');

  const ReviewStatus(this.apiName, this.label, this.emptyMessage);

  final String apiName;

  /// Lithuanian text shown to the user.
  final String label;

  /// Shown when the list filtered by this state has nothing.
  final String emptyMessage;

  static ReviewStatus fromApi(String name) => values.firstWhere((s) => s.apiName == name);
}

class ReportDecision {
  const ReportDecision({required this.status, required this.comment, required this.decidedAt});

  factory ReportDecision.fromJson(Map<String, dynamic> json) => ReportDecision(
        status: ReviewStatus.fromApi(json['status'] as String),
        comment: json['comment'] as String,
        decidedAt: parseServerDateTime(json['decidedAt'] as String),
      );

  final ReviewStatus status;
  final String comment;
  final DateTime decidedAt;
}

/// A report as the administrator sees it.
class AdminReport {
  const AdminReport({
    required this.id,
    required this.status,
    required this.reason,
    required this.comment,
    required this.submittedAt,
    required this.version,
    required this.priceCents,
    required this.observedAt,
    required this.priceMarkedWrong,
    required this.productName,
    required this.volumeMl,
    required this.storeName,
    required this.storeAddress,
    required this.decision,
  });

  factory AdminReport.fromJson(Map<String, dynamic> json) {
    final price = json['price'] as Map<String, dynamic>;
    final product = json['product'] as Map<String, dynamic>;
    final store = json['store'] as Map<String, dynamic>;
    final decision = json['decision'] as Map<String, dynamic>?;
    return AdminReport(
      id: (json['id'] as num).toInt(),
      status: ReviewStatus.fromApi(json['status'] as String),
      reason: ReportReason.values.firstWhere((r) => r.apiName == json['reason']),
      comment: json['comment'] as String?,
      submittedAt: parseServerDateTime(json['submittedAt'] as String),
      version: (json['version'] as num).toInt(),
      priceCents: (price['priceCents'] as num).toInt(),
      observedAt: parseServerDateTime(price['observedAt'] as String),
      priceMarkedWrong: price['status'] == 'Rejected',
      productName: product['name'] as String,
      volumeMl: (product['volumeMl'] as num).toInt(),
      storeName: store['name'] as String,
      storeAddress: store['address'] as String,
      decision: decision == null ? null : ReportDecision.fromJson(decision),
    );
  }

  final int id;
  final ReviewStatus status;
  final ReportReason reason;

  /// What the reporter wrote, if anything.
  final String? comment;
  final DateTime submittedAt;

  /// Sent back with the decision, so a decision on outdated data is refused.
  final int version;

  /// Whole euro cents.
  final int priceCents;
  final DateTime observedAt;
  final bool priceMarkedWrong;
  final String productName;
  final int volumeMl;
  final String storeName;
  final String storeAddress;
  final ReportDecision? decision;
}

class AdminReportPage {
  const AdminReportPage({required this.items, required this.total});

  factory AdminReportPage.fromJson(Map<String, dynamic> json) => AdminReportPage(
        items: [
          for (final item in json['items'] as List<dynamic>)
            AdminReport.fromJson(item as Map<String, dynamic>),
        ],
        total: (json['total'] as num).toInt(),
      );

  final List<AdminReport> items;
  final int total;
}
