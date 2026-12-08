import 'package:alusekis/app.dart';
import 'package:alusekis/core/api/api_client.dart';
import 'package:alusekis/core/router/app_router.dart';
import 'package:alusekis/core/router/routes.dart';
import 'package:alusekis/core/storage/app_preferences.dart';
import 'package:alusekis/core/storage/session_storage.dart';
import 'package:alusekis/features/admin/admin_screen.dart';
import 'package:alusekis/features/admin_catalog/merge_controller.dart';
import 'package:alusekis/features/admin_catalog/merge_screen.dart';
import 'package:alusekis/features/stores/map_provider.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:material_ui/material_ui.dart';
import 'package:shared_preferences/shared_preferences.dart';

import '../../support/fakes.dart';

const _products = '/api/v1/admin/products';
const _preview = '$_products/merge-preview';
const _merge = '$_products/merge';

late FakeApiAdapter _adapter;

Map<String, Object?> _product(int id, String name, [int volume = 500]) => {
      'id': id,
      'name': name,
      'brand': null,
      'volumeMl': volume,
      'version': 0,
      'archivedAt': null,
    };

Map<String, Object> _previewBody() => {
      'source': {'id': 5, 'title': 'Alus dublis, 500 ml', 'version': 2},
      'target': {'id': 7, 'title': 'Alus, 500 ml', 'version': 3},
      'priceCount': 4,
    };

Future<void> _pumpAt(WidgetTester tester, String route, {String role = 'Admin'}) async {
  tester.view.physicalSize = const Size(800, 2400);
  tester.view.devicePixelRatio = 1;
  addTearDown(tester.view.reset);
  SharedPreferences.setMockInitialValues({'age_confirmed': true});
  final prefs = AppPreferences(await SharedPreferences.getInstance());
  _adapter.reply('GET', '/api/v1/auth/me', body: meResponse(role: role));
  await tester.pumpWidget(
    ProviderScope(
      overrides: [
        appPreferencesProvider.overrideWithValue(prefs),
        sessionStorageProvider.overrideWithValue(InMemorySessionStorage('stored')),
        httpClientAdapterProvider.overrideWithValue(_adapter),
        mapProviderProvider.overrideWithValue(const FakeMapProvider()),
      ],
      child: const AlusekisApp(),
    ),
  );
  await tester.pumpAndSettle();
  ProviderScope.containerOf(tester.element(find.byType(AlusekisApp)))
      .read(routerProvider)
      .go(route);
  await tester.pumpAndSettle();
}

Future<void> _tap(WidgetTester tester, Finder finder) async {
  await tester.tap(finder);
  await tester.pumpAndSettle();
}

/// List -> duplicate -> "Sujungti kaip dublikatą".
Future<void> _openMerge(WidgetTester tester) async {
  await _pumpAt(tester, Routes.adminList('products'));
  await _tap(tester, find.text('Alus dublis, 500 ml'));
  await _tap(tester, find.text('Sujungti kaip dublikatą'));
}

Finder _continue() => find.widgetWithText(FilledButton, 'Tęsti');
Finder _inDialog(String text) =>
    find.descendant(of: find.byType(AlertDialog), matching: find.text(text));

void main() {
  setUp(() {
    _adapter = FakeApiAdapter();
    scriptStoreReplies(_adapter);
    _adapter.reply('GET', _products, body: {
      'items': [_product(5, 'Alus dublis'), _product(7, 'Alus'), _product(8, 'Alus', 330)],
      'total': 3,
      'page': 1,
      'pageSize': 20,
    });
    _adapter.reply('GET', '$_products/5', body: _product(5, 'Alus dublis'));
  });

  testWidgets('the duplicate itself is not offered and another volume cannot be chosen',
      (tester) async {
    await _openMerge(tester);

    expect(find.byType(RadioListTile<int>), findsNWidgets(2));
    expect(find.textContaining('Kita talpa – sujungti negalima'), findsOneWidget);
    expect(tester.widget<FilledButton>(_continue()).onPressed, isNull);

    await _tap(tester, find.text('Alus, 330 ml'));
    expect(tester.widget<FilledButton>(_continue()).onPressed, isNull);
  });

  testWidgets('the dialog names both, counts the prices and cancelling merges nothing',
      (tester) async {
    _adapter.reply('GET', _preview, body: _previewBody());
    await _openMerge(tester);

    await _tap(tester, find.text('Alus, 500 ml'));
    await _tap(tester, _continue());

    expect(_inDialog('Alus dublis, 500 ml (Nr. 5)'), findsOneWidget);
    expect(_inDialog('Alus, 500 ml (Nr. 7)'), findsOneWidget);
    expect(_inDialog('Bus perkelta kainų įrašų: 4'), findsOneWidget);
    expect(_inDialog(mergeConsequence), findsOneWidget);
    expect(_adapter.requestsTo('GET', _preview).single.queryParameters,
        {'sourceId': 5, 'targetId': 7});

    await _tap(tester, _inDialog('Atšaukti'));
    expect(_adapter.requestsTo('POST', _merge), isEmpty);
  });

  testWidgets('confirming sends the previewed versions and returns to the list', (tester) async {
    _adapter.reply('GET', _preview, body: _previewBody());
    _adapter.reply('POST', _merge, body: {'sourceId': 5, 'targetId': 7, 'movedPrices': 4});
    await _openMerge(tester);

    await _tap(tester, find.text('Alus, 500 ml'));
    await _tap(tester, _continue());
    await _tap(tester, _inDialog('Sujungti'));

    expect(_adapter.requestsTo('POST', _merge).single.data,
        {'sourceId': 5, 'targetId': 7, 'sourceVersion': 2, 'targetVersion': 3});
    expect(find.text(mergeSavedMessage(4)), findsOneWidget);
    expect(find.text('Pridėti produktą'), findsOneWidget);
  });

  testWidgets('a conflict is explained and "Atnaujinti" starts the choice again', (tester) async {
    _adapter.reply('GET', _preview, body: _previewBody());
    _adapter.replyError('POST', _merge, 409, 'version_conflict');
    await _openMerge(tester);

    await _tap(tester, find.text('Alus, 500 ml'));
    await _tap(tester, _continue());
    await _tap(tester, _inDialog('Sujungti'));

    expect(find.text(mergeChangedMessage), findsOneWidget);
    expect(_continue(), findsNothing);

    await _tap(tester, find.text('Atnaujinti'));
    expect(find.text(mergeChangedMessage), findsNothing);
    expect(tester.widget<FilledButton>(_continue()).onPressed, isNull);
  });

  testWidgets('a lost answer does not claim that nothing was merged', (tester) async {
    _adapter.reply('GET', _preview, body: _previewBody());
    _adapter.replaceWithOffline('POST', _merge);
    await _openMerge(tester);

    await _tap(tester, find.text('Alus, 500 ml'));
    await _tap(tester, _continue());
    await _tap(tester, _inDialog('Sujungti'));

    expect(find.text(mergeUnknownMessage), findsOneWidget);
  });

  testWidgets('a user gets only the explanation and nothing is asked', (tester) async {
    await _pumpAt(tester, Routes.adminMerge('products', 5), role: 'User');

    expect(find.text(adminOnlyMessage), findsOneWidget);
    expect(_adapter.requests.where((r) => r.path.contains('/admin/')), isEmpty);
  });
}
