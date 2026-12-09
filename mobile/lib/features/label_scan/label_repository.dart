import 'dart:typed_data';

import 'package:dio/dio.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/api/api_error_messages_lt.dart';

/// What the server read from a label; a field it could not read is null.
class LabelReading {
  const LabelReading({this.name, this.volumeMl, this.priceCents});

  factory LabelReading.fromJson(Map<String, dynamic> json) => LabelReading(
        name: json['name'] as String?,
        volumeMl: (json['volumeMl'] as num?)?.toInt(),
        priceCents: (json['priceCents'] as num?)?.toInt(),
      );

  final String? name;
  final int? volumeMl;
  final int? priceCents;

  bool get isEmpty => name == null && volumeMl == null && priceCents == null;
}

/// `POST /labels/recognize`. Nothing is saved by this request.
class LabelRepository {
  LabelRepository(this._api);

  /// The server refuses larger images.
  static const int maxImageBytes = 5 * 1024 * 1024;

  /// A model needs longer than ordinary requests.
  static const Duration timeLimit = Duration(seconds: 255);

  final ApiClient _api;

  /// Asks the server whether it can be reached at all.
  Future<bool> isReachable() async {
    try {
      await _api.get('/ping');
      return true;
    } on ApiException {
      return false;
    }
  }

  Future<LabelReading> recognize(Uint8List image, CancelToken cancelToken) async {
    final dynamic data = await _api.post(
      '/labels/recognize',
      body: FormData.fromMap({
        'image': MultipartFile.fromBytes(image, filename: 'label.jpg'),
      }),
      timeout: timeLimit,
      cancelToken: cancelToken,
    );
    try {
      return LabelReading.fromJson(data as Map<String, dynamic>);
    } on TypeError {
      throw const ApiException(
        ApiError(kind: ApiErrorKind.unknown, userMessage: messageForUnknown),
      );
    }
  }
}

final labelRepositoryProvider = Provider<LabelRepository>(
  (ref) => LabelRepository(ref.watch(apiClientProvider)),
);
