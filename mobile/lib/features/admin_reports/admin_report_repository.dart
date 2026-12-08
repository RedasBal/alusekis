import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/api/api_error_messages_lt.dart';
import 'admin_report_models.dart';

/// `/admin/reports`. Administrators only; the server checks the role.
/// Every method throws [ApiException] on failure.
class AdminReportRepository {
  AdminReportRepository(this._api);

  static const int pageSize = 20;

  final ApiClient _api;

  Future<AdminReportPage> list(ReviewStatus status, {int page = 1}) async {
    final dynamic data = await _api.get(
      '/admin/reports',
      queryParameters: {'status': status.apiName, 'page': page, 'pageSize': pageSize},
    );
    return _parse(data, AdminReportPage.fromJson);
  }

  Future<AdminReport> get(int id) async =>
      _parse(await _api.get('/admin/reports/$id'), AdminReport.fromJson);

  /// The one final decision. [version] is the one the administrator saw.
  Future<AdminReport> decide({
    required int id,
    required ReviewStatus status,
    required String comment,
    required int version,
  }) async {
    final dynamic data = await _api.post(
      '/admin/reports/$id/decision',
      body: {'status': status.apiName, 'comment': comment, 'version': version},
    );
    return _parse(data, AdminReport.fromJson);
  }

  T _parse<T>(dynamic data, T Function(Map<String, dynamic>) fromJson) {
    try {
      return fromJson(data as Map<String, dynamic>);
    } on TypeError {
      throw _unreadable;
    } on StateError {
      throw _unreadable; // an unknown status or reason
    } on FormatException {
      throw _unreadable;
    }
  }

  static const _unreadable = ApiException(
    ApiError(kind: ApiErrorKind.unknown, userMessage: messageForUnknown),
  );
}

final adminReportRepositoryProvider = Provider<AdminReportRepository>(
  (ref) => AdminReportRepository(ref.watch(apiClientProvider)),
);
