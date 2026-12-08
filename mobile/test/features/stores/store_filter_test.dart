import 'package:alusekis/app.dart';
import 'package:alusekis/core/api/api_client.dart';
import 'package:alusekis/core/storage/app_preferences.dart';
import 'package:alusekis/core/storage/session_storage.dart';
import 'package:alusekis/features/stores/map_provider.dart';
import 'package:alusekis/features/stores/store_filter.dart';
import 'package:alusekis/features/stores/store_filter_view.dart';
import 'package:alusekis/features/stores/store_models.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:material_ui/material_ui.dart';
import 'package:shared_preferences/shared_preferences.dart';

import '../../support/fakes.dart';

StoreItem _store(int id, String name, String address) =>
    StoreItem(id: id, name: name, address: address, cityName: 'Vilnius');

final _stores = [
  _store(1, 'Iki', 'Žirmūnų g. 64'),
  _store(2, 'Maxima XX', 'Ukmergės g. 282'),
  _store(3, 'Maxima XXX', 'Savanorių pr. 255'),
];

List<int> _ids(StoreFilter filter) => [for (final s in filter.apply(_stores)) s.id];

Future<void> _pumpApp(WidgetTester tester, {Size size = const Size(800, 2400)}) async {
  tester.view.physicalSize = size;
  tester.view.devicePixelRatio = 1;
  addTearDown(tester.view.reset);
  SharedPreferences.setMockInitialValues({'age_confirmed': true});
  final prefs = AppPreferences(await SharedPreferences.getInstance());
  final adapter = FakeApiAdapter();
  scriptStoreReplies(adapter); // Iki and Maxima XX
  await tester.pumpWidget(
    ProviderScope(
      overrides: [
        appPreferencesProvider.overrideWithValue(prefs),
        sessionStorageProvider.overrideWithValue(InMemorySessionStorage()),
        httpClientAdapterProvider.overrideWithValue(adapter),
        mapProviderProvider.overrideWithValue(const FakeMapProvider()),
      ],
      child: const AlusekisApp(),
    ),
  );
  await tester.pumpAndSettle();
}

Future<void> _tap(WidgetTester tester, Finder finder) async {
  await tester.tap(finder);
  await tester.pumpAndSettle();
}

Future<void> _search(WidgetTester tester, String text) async {
  if (find.widgetWithText(ActionChip, 'Ieškoti').evaluate().isNotEmpty) {
    await _tap(tester, find.widgetWithText(ActionChip, 'Ieškoti'));
  }
  await tester.enterText(find.widgetWithText(TextField, 'Ieškoti parduotuvės'), text);
  await tester.pumpAndSettle();
}

void main() {
  group('StoreFilter', () {
    test('a chain is the first word of the name', () {
      expect(chainsIn(_stores), ['Iki', 'Maxima']);
      expect(_ids(const StoreFilter(chains: {'Maxima'})), [2, 3]);
      expect(_ids(const StoreFilter(chains: {'Maxima', 'Iki'})), [1, 2, 3]);
    });

    test('the search ignores case and diacritics and looks at the address too', () {
      expect(_ids(const StoreFilter(query: 'zirmunu')), [1]);
      expect(_ids(const StoreFilter(query: ' MAXIMA xxx ')), [3]);
      expect(_ids(const StoreFilter(query: 'savanoriu', chains: {'Iki'})), isEmpty);
    });

    test('a chain that is not here does not hide everything', () {
      const filter = StoreFilter(chains: {'Lidl'});

      expect(_ids(filter), [1, 2, 3]);
      expect(filter.isActiveFor(_stores), isFalse);
    });
  });

  testWidgets('a chain button filters the map and the list', (tester) async {
    await _pumpApp(tester);
    expect(find.text('pin Iki'), findsOneWidget);
    expect(find.text('pin Maxima XX'), findsOneWidget);

    await _tap(tester, find.widgetWithText(FilterChip, 'Maxima'));
    expect(find.text('pin Iki'), findsNothing);
    expect(find.text('pin Maxima XX'), findsOneWidget);
    expect(find.text('Išvalyti (1 iš 2)'), findsOneWidget);

    await _tap(tester, find.text('Sąrašas'));
    expect(find.widgetWithText(ListTile, 'Maxima XX'), findsOneWidget);
    expect(find.widgetWithText(ListTile, 'Iki'), findsNothing);

    await _tap(tester, find.text('Išvalyti (1 iš 2)'));
    expect(find.widgetWithText(ListTile, 'Iki'), findsOneWidget);
  });

  testWidgets('searching narrows the stores and says when nothing matches', (tester) async {
    await _pumpApp(tester);

    await _search(tester, 'zirmunu');
    expect(find.text('pin Iki'), findsOneWidget);
    expect(find.text('pin Maxima XX'), findsNothing);

    await _search(tester, 'nera tokios');
    expect(find.text(noFilteredStoresMessage), findsOneWidget);

    await _tap(tester, find.text('Išvalyti (0 iš 2)'));
    expect(find.text('pin Iki'), findsOneWidget);
    expect(find.text('pin Maxima XX'), findsOneWidget);
  });

  testWidgets('a small phone has no overflow', (tester) async {
    await _pumpApp(tester, size: const Size(360, 640));

    expect(tester.takeException(), isNull);
    expect(find.widgetWithText(FilterChip, 'Iki'), findsOneWidget);
  });
}
