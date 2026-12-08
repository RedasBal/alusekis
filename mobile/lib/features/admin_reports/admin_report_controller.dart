import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_error.dart';
import '../../core/api/api_error_messages_lt.dart';
import '../../core/api/view_state.dart';
import 'admin_report_models.dart';
import 'admin_report_repository.dart';
import 'admin_reports_controller.dart';

/// Failures worded for the decision: what went wrong and what to do about it.
const String decisionConflictMessage =
    'Sprendimas neišsaugotas: pranešimas jau pakeistas arba išnagrinėtas. '
    'Atnaujinkite ir peržiūrėkite jį iš naujo.';
const String decisionUnknownOutcomeMessage =
    'Negautas serverio atsakymas, todėl neaišku, ar sprendimas išsaugotas. '
    'Atnaujinkite pranešimą ir patikrinkite.';
const String decisionForbiddenMessage =
    'Sprendimas neišsaugotas: ši paskyra neturi administratoriaus teisių. '
    'Prisijunkite administratoriaus paskyra.';
const String decisionGoneMessage =
    'Sprendimas neišsaugotas: šio pranešimo nebėra. Grįžkite į sąrašą.';
const String decisionCommentRequiredMessage = 'Parašykite sprendimo komentarą.';
const String decisionCommentTooLongMessage =
    'Komentaras negali būti ilgesnis nei $maxDecisionCommentLength simbolių.';

class AdminReportState {
  const AdminReportState({
    this.view = const ViewLoading<AdminReport>(),
    this.submitting = false,
    this.commentError,
    this.failure,
    this.needsReload = false,
  });

  final ViewState<AdminReport> view;
  final bool submitting;
  final String? commentError;
  final String? failure;

  /// What the screen shows may be outdated: only "Atnaujinti" is offered.
  final bool needsReload;
}

/// One report and the decision on it.
class AdminReportController extends Notifier<AdminReportState> {
  AdminReportController(this.reportId);

  final int reportId;

  @override
  AdminReportState build() {
    Future<void>.microtask(load);
    return const AdminReportState();
  }

  /// First load, "Bandyti dar kartą" and "Atnaujinti".
  Future<void> load() async {
    state = const AdminReportState();
    ViewState<AdminReport> view;
    try {
      view = ViewSuccess(await ref.read(adminReportRepositoryProvider).get(reportId));
    } on ApiException catch (e) {
      view = ViewError(e.userMessage);
    } catch (_) {
      view = const ViewError<AdminReport>(messageForUnknown);
    }
    if (ref.mounted) {
      state = AdminReportState(view: view);
    }
  }

  /// The trimmed comment, or null after showing what is wrong with it.
  String? checkComment(String raw) {
    final comment = raw.trim();
    final error = comment.isEmpty
        ? decisionCommentRequiredMessage
        : comment.length > maxDecisionCommentLength
            ? decisionCommentTooLongMessage
            : null;
    state = AdminReportState(view: state.view, commentError: error);
    return error == null ? comment : null;
  }

  /// The user changed the comment: old messages no longer apply.
  void onEdited() {
    if (state.commentError != null) {
      state = AdminReportState(view: state.view);
    }
  }

  /// Sends the confirmed choice. Returns true once the server has stored it.
  Future<bool> decide(ReviewStatus status, String comment) async {
    final view = state.view;
    if (view is! ViewSuccess<AdminReport> || state.submitting) {
      return false;
    }
    state = AdminReportState(view: view, submitting: true);

    try {
      final updated = await ref.read(adminReportRepositoryProvider).decide(
            id: reportId,
            status: status,
            comment: comment,
            version: view.data.version,
          );
      if (ref.mounted) {
        state = AdminReportState(view: ViewSuccess(updated));
        _refreshList();
      }
      return true;
    } on ApiException catch (e) {
      if (ref.mounted) {
        state = _failureFor(view, e.error);
        if (e.error.statusCode == 409) {
          _refreshList();
        }
      }
      return false;
    }
  }

  AdminReportState _failureFor(ViewState<AdminReport> view, ApiError error) {
    final status = error.statusCode ?? 0;
    final unknownOutcome = error.kind == ApiErrorKind.network ||
        error.kind == ApiErrorKind.timeout ||
        error.kind == ApiErrorKind.unknown ||
        status >= 500;
    return AdminReportState(
      view: view,
      failure: unknownOutcome
          ? decisionUnknownOutcomeMessage
          : switch (status) {
              403 => decisionForbiddenMessage,
              404 => decisionGoneMessage,
              409 => decisionConflictMessage,
              _ => error.userMessage,
            },
      needsReload: unknownOutcome || status == 409,
    );
  }

  /// The list stays open under this screen (it is the parent route).
  void _refreshList() => ref.read(adminReportsControllerProvider.notifier).load();
}

final adminReportControllerProvider = NotifierProvider.autoDispose
    .family<AdminReportController, AdminReportState, int>(AdminReportController.new);
