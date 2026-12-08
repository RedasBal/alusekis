import 'package:alusekis/app.dart';
import 'package:alusekis/core/api/api_client.dart';
import 'package:alusekis/core/api/api_error_messages_lt.dart';
import 'package:alusekis/core/router/app_router.dart';
import 'package:alusekis/core/router/routes.dart';
import 'package:alusekis/core/storage/app_preferences.dart';
import 'package:alusekis/core/storage/session_storage.dart';
import 'package:alusekis/features/admin_catalog/catalog_form_controller.dart';
import 'package:alusekis/features/admin_catalog/catalog_form_screen.dart';
import 'package:alusekis/features/admin_catalog/catalog_list_controller.dart';
import 'package:alusekis/features/admin_catalog/catalog_models.dart';
import 'package:alusekis/features/stores/map_provider.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:material_ui/material_ui.dart';
import 'package:shared_preferences/shared_preferences.dart';

import '../../support/fakes.dart';

const _stores = '/api/v1/admin/stores';
const _products = '/api/v1/admin/products';

late FakeApiAdapter _adapter;

Map<String, Object?> _product({int version = 0, String? archivedAt}) => {
      'id': 5,
      'name': 'Švyturys Ekstra',
      'brand': 'Švyturys',
      'volumeMl': 500,
      'version': version,
      'archivedAt': archivedAt,
    };

Map<String, Object?> _store() => {
      'id': 3,
      'name': 'Šilas',
      'address': 'Ozo g. 1',
      'city': {'id': 1, 'name': 'Vilnius'},
      'latitude': 54.7,
      'longitude': 25.2,
      'version': 0,
      'archivedAt': null,
    };

Map<String, Object> _page(List<Object?> items) =>
    {'items': items, 'total': items.length, 'page': 1, 'pageSize': 20};

/// The app, signed in as an administrator, on the list of [kind].
Future<void> _openList(WidgetTester tester, String kind) async {
  tester.view.physicalSize = const Size(800, 2400);
  tester.view.devicePixelRatio = 1;
  addTearDown(tester.view.reset);
  SharedPreferences.setMockInitialValues({'age_confirmed': true});
  final prefs = AppPreferences(await SharedPreferences.getInstance());
  _adapter.reply('GET', '/api/v1/auth/me', body: meResponse(role: 'Admin'));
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
      .go(Routes.adminList(kind));
  await tester.pumpAndSettle();
}

Future<void> _tap(WidgetTester tester, Finder finder) async {
  await tester.ensureVisible(finder);
  await tester.tap(finder);
  await tester.pumpAndSettle();
}

Future<void> _enter(WidgetTester tester, String key, String text) async {
  await tester.enterText(find.byKey(ValueKey('field-$key')), text);
  await tester.pumpAndSettle();
}

Finder _save() => find.widgetWithText(FilledButton, 'Išsaugoti');
Finder _inDialog(String text) =>
    find.descendant(of: find.byType(AlertDialog), matching: find.text(text));

Map<String, dynamic> _sent(String method, String path) =>
    _adapter.requestsTo(method, path).single.data as Map<String, dynamic>;

Future<void> _openProduct(WidgetTester tester) async {
  await _openList(tester, 'products');
  await _tap(tester, find.text('Švyturys Ekstra, 500 ml'));
}

void main() {
  setUp(() {
    _adapter = FakeApiAdapter();
    scriptStoreReplies(_adapter);
  });

  test('the field rules match the server limits', () {
    CatalogField field(CatalogKind kind, String key) =>
        kind.fields.firstWhere((f) => f.key == key);
    final latitude = field(CatalogKind.stores, 'latitude');
    expect(latitude.parse('-90'), -90.0);
    expect(latitude.parse('54,5'), 54.5);
    for (final bad in ['90.1', '-90.1', 'abc', 'NaN', 'Infinity', '']) {
      expect(latitude.parse(bad), isNull, reason: bad);
    }
    expect(field(CatalogKind.stores, 'longitude').parse('180'), 180.0);
    final volume = field(CatalogKind.products, 'volumeMl');
    expect(volume.parse('50000'), 50000);
    for (final bad in ['0', '50001', '0,5']) {
      expect(volume.parse(bad), isNull, reason: bad);
    }
    final name = field(CatalogKind.products, 'name');
    expect(name.parse('a'), isNull);
    expect(name.parse(' ab '), 'ab');
  });

  test('archived and outdated answers have Lithuanian texts', () {
    for (final code in ['store_archived', 'product_archived', 'version_conflict']) {
      expect(messageForServerError(code: code, statusCode: 409), isNot('Toks įrašas jau yra.'));
    }
  });

  testWidgets('the list can be searched and can include archived entries', (tester) async {
    _adapter.reply('GET', _products, body: _page([_product()]));
    _adapter.reply('GET', _products, body: _page([]));
    await _openList(tester, 'products');
    expect(find.text('Švyturys Ekstra, 500 ml'), findsOneWidget);

    await tester.enterText(find.byType(TextField), 'nera');
    await tester.pump(CatalogListController.searchDelay);
    await tester.pumpAndSettle();
    expect(find.text('Produktų nerasta.'), findsOneWidget);
    expect(_adapter.requestsTo('GET', _products).last.queryParameters['q'], 'nera');

    await _tap(tester, find.text('Rodyti archyvuotus'));
    expect(_adapter.requestsTo('GET', _products).last.queryParameters['includeArchived'], true);
  });

  testWidgets('a new store: required fields are marked and errors stand next to them',
      (tester) async {
    _adapter.reply('GET', _stores, body: _page([]));
    await _openList(tester, 'stores');
    await _tap(tester, find.text('Pridėti parduotuvę'));

    expect(find.text('Laukai, pažymėti *, yra privalomi.'), findsOneWidget);
    expect(find.text('Platuma *'), findsOneWidget);
    await _enter(tester, 'latitude', '91');
    await _tap(tester, _save());

    for (final field in CatalogKind.stores.fields) {
      expect(find.text(field.invalidMessage), findsOneWidget, reason: field.key);
    }
    expect(_adapter.requestsTo('POST', _stores), isEmpty);
  });

  testWidgets('a filled store form is sent with numbers, then the list is reloaded', (tester) async {
    _adapter.reply('GET', _stores, body: _page([]));
    _adapter.reply('GET', _stores, body: _page([_store()]));
    _adapter.reply('POST', _stores, status: 201, body: _store());
    await _openList(tester, 'stores');
    await _tap(tester, find.text('Pridėti parduotuvę'));

    await _enter(tester, 'name', 'Šilas');
    await _enter(tester, 'address', 'Ozo g. 1');
    await _tap(tester, find.byType(DropdownMenu<int>));
    await _tap(tester, find.text('Vilnius').last);
    await _enter(tester, 'latitude', '54,7');
    await _enter(tester, 'longitude', '25.2');
    await _tap(tester, _save());

    expect(_sent('POST', _stores), {
      'name': 'Šilas',
      'address': 'Ozo g. 1',
      'cityId': 1,
      'latitude': 54.7,
      'longitude': 25.2,
    });
    expect(find.text(catalogSavedMessage), findsOneWidget);
    expect(find.text('Šilas'), findsOneWidget); // back on the reloaded list
  });

  testWidgets('a duplicate is explained next to the name', (tester) async {
    _adapter.reply('GET', _products, body: _page([]));
    _adapter.replyError('POST', _products, 409, 'product_exists');
    await _openList(tester, 'products');
    await _tap(tester, find.text('Pridėti produktą'));

    await _enter(tester, 'name', 'Švyturys');
    await _enter(tester, 'volumeMl', '500');
    await _tap(tester, _save());

    expect(find.text(CatalogKind.products.existsMessage), findsOneWidget);
    expect(find.text(catalogSavedMessage), findsNothing);
  });

  testWidgets('editing sends the version the administrator saw', (tester) async {
    _adapter.reply('GET', _products, body: _page([_product()]));
    _adapter.reply('GET', '$_products/5', body: _product(version: 4));
    _adapter.reply('PUT', '$_products/5', body: _product(version: 5));
    await _openProduct(tester);

    await _enter(tester, 'volumeMl', '330');
    await _tap(tester, _save());

    expect(_sent('PUT', '$_products/5'),
        {'name': 'Švyturys Ekstra', 'brand': 'Švyturys', 'volumeMl': 330, 'version': 4});
    expect(find.text(catalogSavedMessage), findsOneWidget);
  });

  testWidgets('a stale version is explained and "Atnaujinti" fills the current data',
      (tester) async {
    _adapter.reply('GET', _products, body: _page([_product()]));
    _adapter.reply('GET', '$_products/5', body: _product());
    _adapter.reply('GET', '$_products/5', body: {..._product(version: 1), 'name': 'Pakeistas'});
    _adapter.replyError('PUT', '$_products/5', 409, 'version_conflict');
    await _openProduct(tester);

    await _tap(tester, _save());
    expect(find.text(catalogConflictMessage), findsOneWidget);
    expect(_save(), findsNothing);

    await _tap(tester, find.text('Atnaujinti'));
    expect(find.text('Pakeistas'), findsOneWidget);
    expect(find.text(catalogConflictMessage), findsNothing);
  });

  testWidgets('archiving asks first and only then sends', (tester) async {
    _adapter.reply('GET', _products, body: _page([_product()]));
    _adapter.reply('GET', '$_products/5', body: _product(version: 2));
    _adapter.reply('POST', '$_products/5/archive',
        body: _product(version: 3, archivedAt: '2026-11-25T08:00:00Z'));
    await _openProduct(tester);

    await _tap(tester, find.text('Archyvuoti'));
    expect(_inDialog('Švyturys Ekstra, 500 ml'), findsOneWidget);
    expect(_inDialog(archiveConsequence), findsOneWidget);
    await _tap(tester, _inDialog('Atšaukti'));
    expect(_adapter.requestsTo('POST', '$_products/5/archive'), isEmpty);

    await _tap(tester, find.text('Archyvuoti'));
    await _tap(tester, _inDialog('Archyvuoti'));
    expect(_sent('POST', '$_products/5/archive'), {'version': 2});
    expect(find.text(catalogArchivedMessage), findsOneWidget);
  });

  testWidgets('an archived entry is read only', (tester) async {
    _adapter.reply('GET', _products,
        body: _page([_product(archivedAt: '2026-11-25T08:00:00Z')]));
    _adapter.reply('GET', '$_products/5', body: _product(archivedAt: '2026-11-25T08:00:00Z'));
    await _openList(tester, 'products');
    expect(find.text('Švyturys · Archyvuota'), findsOneWidget);

    await _tap(tester, find.text('Švyturys Ekstra, 500 ml'));

    expect(find.text(catalogReadOnlyMessage), findsOneWidget);
    expect(_save(), findsNothing);
    expect(find.text('Archyvuoti'), findsNothing);
  });
}
