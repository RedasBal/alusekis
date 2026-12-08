import 'dart:async';

import 'package:dio/dio.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_error.dart';
import 'label_repository.dart';
import 'photo_source.dart';

/// What went wrong and what to do; typing the values in always stays possible.
const String scanNoConnectionMessage =
    'Nepavyko atpažinti: nėra ryšio su serveriu. Įveskite duomenis ranka arba bandykite dar kartą.';
const String scanTimeoutMessage =
    'Atpažinimas užtruko ilgiau nei 20 s. Įveskite duomenis ranka arba bandykite dar kartą.';
const String scanUnavailableMessage = 'Atpažinimas šiuo metu neveikia. Įveskite duomenis ranka.';
const String scanLimitMessage =
    'Pasiektas atpažinimų limitas (10 per valandą). Įveskite duomenis ranka arba bandykite vėliau.';
const String scanTooLargeMessage =
    'Nuotrauka per didelė. Pasirinkite mažesnę arba įveskite duomenis ranka.';
const String scanFailedMessage =
    'Nepavyko atpažinti etiketės. Nufotografuokite ją iš arčiau arba įveskite duomenis ranka.';
const String scanCameraDeniedMessage =
    'Be kameros leidimo fotografuoti negalima. Įkelkite nuotrauką iš galerijos arba įveskite duomenis ranka.';
const String scanPickFailedMessage =
    'Nepavyko atidaryti nuotraukos. Bandykite dar kartą arba įveskite duomenis ranka.';
const String scanCancelledMessage = 'Atpažinimas atšauktas.';

enum ScanPhase { idle, picking, sending, filled, failed }

class LabelScanState {
  const LabelScanState({this.phase = ScanPhase.idle, this.online, this.message, this.reading});

  final ScanPhase phase;

  /// Null while checking.
  final bool? online;
  final String? message;

  /// Set when [phase] is [ScanPhase.filled].
  final LabelReading? reading;

  bool get busy => phase == ScanPhase.picking || phase == ScanPhase.sending;
}

/// Takes a photo, sends it and hands the reading to the form. It never saves
/// anything. [LabelScanController.form] only separates the two forms' states.
class LabelScanController extends Notifier<LabelScanState> {
  LabelScanController(this.form);

  final String form;

  CancelToken? _request;
  Timer? _timer;
  int _ticket = 0;

  @override
  LabelScanState build() {
    ref.onDispose(() {
      _timer?.cancel();
      _request?.cancel();
    });
    Future<void>.microtask(checkConnection);
    return const LabelScanState();
  }

  Future<void> checkConnection() async {
    state = const LabelScanState();
    final online = await ref.read(labelRepositoryProvider).isReachable();
    if (ref.mounted && !state.busy) {
      state = LabelScanState(online: online);
    }
  }

  Future<void> scan(PhotoOrigin origin) async {
    if (state.busy) {
      return;
    }
    final ticket = ++_ticket;
    state = const LabelScanState(phase: ScanPhase.picking, online: true);

    final PickedPhoto? photo;
    try {
      photo = await ref.read(photoSourceProvider).take(origin);
    } on CameraDeniedException {
      _finish(ticket, ScanPhase.failed, message: scanCameraDeniedMessage);
      return;
    } catch (_) {
      _finish(ticket, ScanPhase.failed, message: scanPickFailedMessage);
      return;
    }
    if (photo == null) {
      _finish(ticket, ScanPhase.idle);
      return;
    }

    try {
      if (!ref.mounted || ticket != _ticket) {
        return; // the form was closed while the camera was open
      }
      if (photo.bytes.length > LabelRepository.maxImageBytes) {
        _finish(ticket, ScanPhase.failed, message: scanTooLargeMessage);
        return;
      }
      await _send(ticket, photo);
    } finally {
      await photo.discard(); // after success, failure and cancelling alike
    }
  }

  /// "Atšaukti atpažinimą".
  void cancel() {
    if (state.phase != ScanPhase.sending) {
      return;
    }
    _ticket++;
    _timer?.cancel();
    _request?.cancel();
    state = const LabelScanState(online: true, message: scanCancelledMessage);
  }

  Future<void> _send(int ticket, PickedPhoto photo) async {
    state = const LabelScanState(phase: ScanPhase.sending, online: true);
    final request = _request = CancelToken();
    var timedOut = false;
    _timer = Timer(LabelRepository.timeLimit, () {
      timedOut = true;
      request.cancel();
    });

    try {
      final reading = await ref.read(labelRepositoryProvider).recognize(photo.bytes, request);
      if (reading.isEmpty) {
        _finish(ticket, ScanPhase.failed, message: scanFailedMessage);
      } else {
        _finish(ticket, ScanPhase.filled, reading: reading);
      }
    } on ApiException catch (e) {
      _finish(
        ticket,
        ScanPhase.failed,
        message: timedOut ? scanTimeoutMessage : _messageFor(e.error),
      );
    } finally {
      if (ticket == _ticket) {
        _timer?.cancel();
      }
    }
  }

  String _messageFor(ApiError error) {
    if (error.kind == ApiErrorKind.timeout) {
      return scanTimeoutMessage;
    }
    if (error.kind == ApiErrorKind.network) {
      return scanNoConnectionMessage;
    }
    return switch (error.statusCode) {
      429 => scanLimitMessage,
      413 => scanTooLargeMessage,
      503 => scanUnavailableMessage,
      504 => scanTimeoutMessage,
      401 || 403 => error.userMessage,
      _ => scanFailedMessage,
    };
  }

  /// Ignored when the scan was cancelled or the form closed meanwhile.
  void _finish(int ticket, ScanPhase phase, {String? message, LabelReading? reading}) {
    if (ref.mounted && ticket == _ticket) {
      state = LabelScanState(phase: phase, online: true, message: message, reading: reading);
    }
  }
}

final labelScanControllerProvider = NotifierProvider.autoDispose
    .family<LabelScanController, LabelScanState, String>(LabelScanController.new);
