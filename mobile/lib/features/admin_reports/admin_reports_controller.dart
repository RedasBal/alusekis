import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_error.dart';
import '../../core/api/api_error_messages_lt.dart';
import '../../core/api/view_state.dart';
import 'admin_report_models.dart';
import 'admin_report_repository.dart';

class AdminReportsState {
  const AdminReportsState({
    this.filter = ReviewStatus.fresh,
    this.view = const ViewLoading<AdminReportPage>(),
    this.loadingMore = false,
    this.moreError,
  });

  final ReviewStatus filter;
  final ViewState<AdminReportPage> view;
  final bool loadingMore;

  /// "Rodyti daugiau" failed; the already shown reports stay.
  final String? moreError;
}

/// The administrator's list of reports, filtered by state.
class AdminReportsController extends Notifier<AdminReportsState> {
  int _ticket = 0;
  int _page = 1;

  @override
  AdminReportsState build() {
    Future<void>.microtask(load);
    return const AdminReportsState();
  }

  /// First page: on opening, on "Bandyti dar kartą" and after a decision.
  Future<void> load() async {
    final ticket = ++_ticket;
    final filter = state.filter;
    state = AdminReportsState(filter: filter);

    ViewState<AdminReportPage> view;
    try {
      final page = await ref.read(adminReportRepositoryProvider).list(filter);
      view = page.items.isEmpty ? const ViewEmpty<AdminReportPage>() : ViewSuccess(page);
    } on ApiException catch (e) {
      view = ViewError(e.userMessage);
    } catch (_) {
      view = const ViewError<AdminReportPage>(messageForUnknown);
    }

    // The filter was switched meanwhile: this answer is stale.
    if (ref.mounted && ticket == _ticket) {
      _page = 1;
      state = AdminReportsState(filter: filter, view: view);
    }
  }

  void setFilter(ReviewStatus filter) {
    if (filter == state.filter) {
      return;
    }
    state = AdminReportsState(filter: filter);
    load();
  }

  Future<void> loadMore() async {
    final view = state.view;
    if (view is! ViewSuccess<AdminReportPage> || state.loadingMore) {
      return;
    }
    final ticket = _ticket;
    final filter = state.filter;
    state = AdminReportsState(filter: filter, view: view, loadingMore: true);

    try {
      final next = await ref.read(adminReportRepositoryProvider).list(filter, page: _page + 1);
      if (!ref.mounted || ticket != _ticket) {
        return;
      }
      _page++;
      final known = {for (final report in view.data.items) report.id};
      state = AdminReportsState(
        filter: filter,
        view: ViewSuccess(
          AdminReportPage(
            items: [...view.data.items, ...next.items.where((r) => !known.contains(r.id))],
            total: next.total,
          ),
        ),
      );
    } on ApiException catch (e) {
      if (ref.mounted && ticket == _ticket) {
        state = AdminReportsState(filter: filter, view: view, moreError: e.userMessage);
      }
    }
  }
}

final adminReportsControllerProvider =
    NotifierProvider.autoDispose<AdminReportsController, AdminReportsState>(
  AdminReportsController.new,
);
