import 'dart:async';
import 'dart:io';
import 'dart:typed_data';

import 'package:alusekis/core/api/api_client.dart';
import 'package:alusekis/core/storage/app_preferences.dart';
import 'package:alusekis/core/storage/session_storage.dart';
import 'package:alusekis/features/add_product/add_product_models.dart';
import 'package:alusekis/features/add_product/add_product_screen.dart';
import 'package:alusekis/features/label_scan/label_scan_controller.dart';
import 'package:alusekis/features/label_scan/label_scan_panel.dart';
import 'package:alusekis/features/label_scan/photo_source.dart';
import 'package:alusekis/features/submit_price/submit_price_models.dart';
import 'package:alusekis/features/submit_price/submit_price_screen.dart';
import 'package:dio/dio.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:material_ui/material_ui.dart';
import 'package:shared_preferences/shared_preferences.dart';

import '../../support/fakes.dart';

const _recognize = '/api/v1/labels/recognize';

/// No camera and no files: hands out bytes and counts the clean-ups.
class _FakePhotos implements PhotoSource {
  final List<PhotoOrigin> asked = [];
  int discarded = 0;
  bool denyCamera = false;
  bool userBacksOut = false;

  @override
  Future<PickedPhoto?> take(PhotoOrigin origin) async {
    asked.add(origin);
    if (denyCamera && origin == PhotoOrigin.camera) {
      throw const CameraDeniedException();
    }
    return userBacksOut
        ? null
        : PickedPhoto(Uint8List.fromList([0xFF, 0xD8, 0xFF]), () async => discarded++);
  }
}

/// Answers the connection check and never answers recognition.
class _SilentAdapter implements HttpClientAdapter {
  final List<RequestOptions> requests = [];

  @override
  Future<ResponseBody> fetch(
    RequestOptions options,
    Stream<Uint8List>? requestStream,
    Future<void>? cancelFuture,
  ) async {
    if (options.path == '/api/v1/ping') {
      return ResponseBody.fromString('{}', 200, headers: {
        Headers.contentTypeHeader: [Headers.jsonContentType],
      });
    }
    requests.add(options);
    return Completer<ResponseBody>().future;
  }

  @override
  void close({bool force = false}) {}
}

late FakeApiAdapter _adapter;
late _FakePhotos _photos;

Future<void> _pump(WidgetTester tester, Widget screen, {HttpClientAdapter? adapter}) async {
  tester.view.physicalSize = const Size(800, 2400);
  tester.view.devicePixelRatio = 1;
  addTearDown(tester.view.reset);
  SharedPreferences.setMockInitialValues({'age_confirmed': true});
  final prefs = AppPreferences(await SharedPreferences.getInstance());
  await tester.pumpWidget(
    ProviderScope(
      overrides: [
        appPreferencesProvider.overrideWithValue(prefs),
        sessionStorageProvider.overrideWithValue(InMemorySessionStorage('token')),
        httpClientAdapterProvider.overrideWithValue(adapter ?? _adapter),
        photoSourceProvider.overrideWithValue(_photos),
      ],
      child: MaterialApp(home: screen),
    ),
  );
  await tester.pumpAndSettle();
}

Widget _productForm() => const AddProductScreen(
      target: AddProductTarget(storeId: 1, storeName: 'Iki'),
    );

Widget _priceForm() => const SubmitPriceScreen(
      target: SubmitPriceTarget(
        productId: 7,
        productName: 'Švyturys Ekstra',
        volumeMl: 500,
        storeId: 1,
        storeName: 'Iki',
      ),
    );

void _read({String? name, int? volumeMl, int? priceCents}) => _adapter.reply(
      'POST',
      _recognize,
      body: {'name': name, 'volumeMl': volumeMl, 'priceCents': priceCents},
    );

Future<void> _tap(WidgetTester tester, String text) async {
  await tester.tap(find.text(text));
  await tester.pumpAndSettle();
}

/// The text of the form's fields, top to bottom.
List<String> _fields(WidgetTester tester) => [
      for (final field in tester.widgetList<TextField>(find.byType(TextField)))
        field.controller!.text,
    ];

void main() {
  setUp(() {
    _adapter = FakeApiAdapter();
    _photos = _FakePhotos();
  });

  testWidgets('success fills the fields, which stay editable; nothing is saved', (tester) async {
    _read(name: 'Švyturys Ekstra', volumeMl: 500, priceCents: 149);
    await _pump(tester, _productForm());
    expect(_photos.asked, isEmpty); // nothing is asked for when the form opens

    await _tap(tester, 'Fotografuoti etiketę');

    expect(_photos.asked, [PhotoOrigin.camera]);
    expect(_fields(tester), ['Švyturys Ekstra', '500', '1,49']);
    expect(find.text(scanFilledMessage), findsOneWidget);
    expect(_photos.discarded, 1);
    expect(_adapter.requests.map((r) => r.path), [_recognize]); // no product, no price

    await tester.enterText(find.byType(TextField).at(2), '1,59');
    expect(_fields(tester).last, '1,59');
  });

  testWidgets('a partial result keeps what the user had typed', (tester) async {
    _read(priceCents: 205);
    await _pump(tester, _productForm());
    await tester.enterText(find.byType(TextField).at(0), 'Mano alus');
    await tester.enterText(find.byType(TextField).at(1), '330');

    await _tap(tester, 'Įkelti nuotrauką');

    expect(_photos.asked, [PhotoOrigin.gallery]);
    expect(_fields(tester), ['Mano alus', '330', '2,05']);
  });

  testWidgets('the price form takes only the price and shows what the label names', (tester) async {
    _read(name: 'Kitas alus', volumeMl: 330, priceCents: 99);
    await _pump(tester, _priceForm());

    await _tap(tester, 'Fotografuoti etiketę');

    expect(_fields(tester), ['0,99']);
    expect(find.text('Etiketėje perskaityta: Kitas alus, 330 ml'), findsOneWidget);
    expect(find.text('Švyturys Ekstra'), findsOneWidget); // the product does not change
    expect(_adapter.requestsTo('POST', '/api/v1/prices'), isEmpty);
  });

  for (final (status, code, message) in [
    (502, 'recognition_failed', scanFailedMessage),
    (503, 'recognition_unavailable', scanUnavailableMessage),
    (504, 'recognition_timeout', scanTimeoutMessage),
    (429, 'too_many_requests', scanLimitMessage),
  ]) {
    testWidgets('error $code is explained and typing stays possible', (tester) async {
      _adapter.replyError('POST', _recognize, status, code);
      await _pump(tester, _priceForm());
      await tester.enterText(find.byType(TextField), '1,20');

      await _tap(tester, 'Fotografuoti etiketę');

      expect(find.text(message), findsOneWidget);
      expect(find.textContaining(code), findsNothing);
      expect(_fields(tester), ['1,20']);
      expect(_photos.discarded, 1);
      expect(tester.widget<TextField>(find.byType(TextField)).enabled, isTrue);
    });
  }

  testWidgets('a label with nothing readable says so', (tester) async {
    _read();
    await _pump(tester, _priceForm());

    await _tap(tester, 'Fotografuoti etiketę');

    expect(find.text(scanFailedMessage), findsOneWidget);
  });

  testWidgets('cancelling stops the recognition, deletes the photo and changes nothing',
      (tester) async {
    final silent = _SilentAdapter();
    await _pump(tester, _priceForm(), adapter: silent);

    await tester.tap(find.text('Fotografuoti etiketę'));
    await tester.pump();
    await tester.pump(const Duration(milliseconds: 100));
    expect(find.byType(LinearProgressIndicator), findsOneWidget);

    await _tap(tester, 'Atšaukti atpažinimą');

    expect(find.text(scanCancelledMessage), findsOneWidget);
    expect(find.byType(LinearProgressIndicator), findsNothing);
    expect(_fields(tester), ['']);
    expect(_photos.discarded, 1);
    expect(silent.requests, hasLength(1));
  });

  testWidgets('after 20 seconds the recognition gives up', (tester) async {
    await _pump(tester, _priceForm(), adapter: _SilentAdapter());

    await tester.tap(find.text('Fotografuoti etiketę'));
    await tester.pump();
    await tester.pump(const Duration(seconds: 19));
    expect(find.byType(LinearProgressIndicator), findsOneWidget);

    await tester.pump(const Duration(seconds: 2));
    await tester.pumpAndSettle();

    expect(find.text(scanTimeoutMessage), findsOneWidget);
    expect(_photos.discarded, 1);
  });

  testWidgets('a refused camera leaves the gallery and typing', (tester) async {
    _photos.denyCamera = true;
    _read(priceCents: 149);
    await _pump(tester, _priceForm());

    await _tap(tester, 'Fotografuoti etiketę');
    expect(find.text(scanCameraDeniedMessage), findsOneWidget);
    expect(_adapter.requestsTo('POST', _recognize), isEmpty);

    await _tap(tester, 'Įkelti nuotrauką');
    expect(_fields(tester), ['1,49']);
  });

  testWidgets('backing out of the camera sends nothing', (tester) async {
    _photos.userBacksOut = true;
    await _pump(tester, _priceForm());

    await _tap(tester, 'Fotografuoti etiketę');

    expect(_adapter.requests, isEmpty);
    expect(find.text(scanFailedMessage), findsNothing);
  });

  testWidgets('without a connection the buttons are disabled and say why', (tester) async {
    _adapter.replaceWithOffline('GET', '/api/v1/ping');
    await _pump(tester, _priceForm());

    expect(find.text(scanOfflineMessage), findsOneWidget);
    await tester.tap(find.text('Fotografuoti etiketę'), warnIfMissed: false);
    await tester.pumpAndSettle();
    expect(_photos.asked, isEmpty);

    _adapter.replace('GET', '/api/v1/ping', body: {'status': 'ok'});
    await _tap(tester, 'Tikrinti ryšį');
    expect(find.text(scanOfflineMessage), findsNothing);
  });

  group('deleting the copies of a photo', () {
    const uuid = '0f8fad5b-d9cb-469f-a165-70867728950e';
    late Directory cache;

    File make(String path) => File('${cache.path}/$path')..createSync(recursive: true);

    setUp(() => cache = Directory.systemTemp.createTempSync('alusekis_cache'));
    tearDown(() => cache.deleteSync(recursive: true));

    test('removes the scaled gallery photo and the copy it was made from', () async {
      final scaled = make('scaled_IMG_1.jpg');
      final copy = make('$uuid/IMG_1.jpg');
      final unrelated = make('other.json');

      await deletePickedCopies(scaled.path);

      expect(scaled.existsSync(), isFalse);
      expect(copy.existsSync(), isFalse);
      expect(copy.parent.existsSync(), isFalse);
      expect(unrelated.existsSync(), isTrue);
    });

    test('removes a camera shot', () async {
      final shot = make('${uuid}123.jpg');

      await deletePickedCopies(shot.path);

      expect(shot.existsSync(), isFalse);
    });

    test('never touches a picture that is not a copy of ours', () async {
      final original = make('DCIM/Camera/IMG_1.jpg');

      await deletePickedCopies(original.path);

      expect(original.existsSync(), isTrue);
    });
  });
}
