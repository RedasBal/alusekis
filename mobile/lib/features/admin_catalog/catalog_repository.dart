import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_client.dart';
import '../../core/api/api_error.dart';
import '../../core/api/api_error_messages_lt.dart';
import 'catalog_models.dart';

/// `/admin/stores` and `/admin/products`. Administrators only; the server
/// checks the role. Every method throws [ApiException] on failure.
class CatalogRepository {
  CatalogRepository(this._api);

  static const int pageSize = 20;

  final ApiClient _api;

  Future<CatalogPage> list(
    CatalogKind kind, {
    required String query,
    required bool includeArchived,
    int page = 1,
  }) async {
    final dynamic data = await _api.get(
      '/admin/${kind.name}',
      queryParameters: {
        if (query.isNotEmpty) 'q': query,
        'includeArchived': includeArchived,
        'page': page,
        'pageSize': pageSize,
      },
    );
    return _parse(() {
      final map = data as Map<String, dynamic>;
      return CatalogPage(
        items: [
          for (final item in map['items'] as List<dynamic>)
            CatalogItem.fromJson(kind, item as Map<String, dynamic>),
        ],
        total: (map['total'] as num).toInt(),
      );
    });
  }

  Future<CatalogItem> get(CatalogKind kind, int id) async =>
      _item(kind, await _api.get('/admin/${kind.name}/$id'));

  Future<CatalogItem> create(CatalogKind kind, Map<String, Object> values) async =>
      _item(kind, await _api.post('/admin/${kind.name}', body: values));

  Future<CatalogItem> update(
    CatalogKind kind,
    int id,
    Map<String, Object> values,
    int version,
  ) async =>
      _item(
        kind,
        await _api.put('/admin/${kind.name}/$id', body: {...values, 'version': version}),
      );

  Future<CatalogItem> archive(CatalogKind kind, int id, int version) async => _item(
        kind,
        await _api.post('/admin/${kind.name}/$id/archive', body: {'version': version}),
      );

  Future<MergePreview> mergePreview(CatalogKind kind, int sourceId, int targetId) async {
    final dynamic data = await _api.get(
      '/admin/${kind.name}/merge-preview',
      queryParameters: {'sourceId': sourceId, 'targetId': targetId},
    );
    return _parse(() => MergePreview.fromJson(data as Map<String, dynamic>));
  }

  /// Merges exactly what [preview] described; refused if it changed meanwhile.
  Future<void> merge(CatalogKind kind, MergePreview preview) => _api.post(
        '/admin/${kind.name}/merge',
        body: {
          'sourceId': preview.sourceId,
          'targetId': preview.targetId,
          'sourceVersion': preview.sourceVersion,
          'targetVersion': preview.targetVersion,
        },
      );

  CatalogItem _item(CatalogKind kind, dynamic data) =>
      _parse(() => CatalogItem.fromJson(kind, data as Map<String, dynamic>));

  T _parse<T>(T Function() parse) {
    try {
      return parse();
    } on TypeError {
      throw const ApiException(
        ApiError(kind: ApiErrorKind.unknown, userMessage: messageForUnknown),
      );
    }
  }
}

final catalogRepositoryProvider = Provider<CatalogRepository>(
  (ref) => CatalogRepository(ref.watch(apiClientProvider)),
);
