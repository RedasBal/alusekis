import 'package:alusekis/app.dart';
import 'package:alusekis/core/api/api_client.dart';
import 'package:alusekis/core/storage/app_preferences.dart';
import 'package:alusekis/core/storage/session_storage.dart';
import 'package:alusekis/features/stores/google_maps_provider.dart';
import 'package:alusekis/features/stores/location_service.dart';
import 'package:alusekis/features/stores/store_models.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:google_maps_flutter/google_maps_flutter.dart';
import 'package:material_ui/material_ui.dart';
import 'package:shared_preferences/shared_preferences.dart';

import '../../support/fakes.dart';

/// The "Parduotuvės" screen with the real Google Maps adapter. The native map
/// does not exist in tests, so what it is given is checked.
late FakeApiAdapter _adapter;

const _stores = '/api/v1/stores';

Future<void> _pumpApp(WidgetTester tester, {LocationService? location}) async {
  tester.view.physicalSize = const Size(800, 2400);
  tester.view.devicePixelRatio = 1;
  addTearDown(tester.view.reset);
  SharedPreferences.setMockInitialValues({'age_confirmed': true});
  final prefs = AppPreferences(await SharedPreferences.getInstance());
  await tester.pumpWidget(
    ProviderScope(
      overrides: [
        appPreferencesProvider.overrideWithValue(prefs),
        sessionStorageProvider.overrideWithValue(InMemorySessionStorage()),
        httpClientAdapterProvider.overrideWithValue(_adapter),
        if (location != null) locationServiceProvider.overrideWithValue(location),
      ],
      child: const AlusekisApp(),
    ),
  );
  await tester.pumpAndSettle();
}

GoogleMap _map(WidgetTester tester) => tester.widget<GoogleMap>(find.byType(GoogleMap));

Marker _marker(WidgetTester tester, MarkerId id) =>
    _map(tester).markers.singleWhere((m) => m.markerId == id);

void main() {
  setUp(() {
    _adapter = FakeApiAdapter();
    scriptStoreReplies(_adapter);
  });

  testWidgets('the chosen city shows a marker for every store, without any GPS', (tester) async {
    final location = FakeLocationService(
      const LocationResult.failure(LocationFailure.denied),
    );
    await _pumpApp(tester, location: location);

    expect(_map(tester).markers.map((m) => m.markerId), {storeMarkerId(1), storeMarkerId(2)});
    final iki = _marker(tester, storeMarkerId(1));
    expect(iki.infoWindow.title, 'Iki');
    expect(iki.infoWindow.snippet, 'Žirmūnų g. 64');
    expect(location.calls, 0);
    expect(_map(tester).myLocationEnabled, isFalse); // no continuous tracking
  });

  testWidgets('tapping a marker shows the name and the address', (tester) async {
    await _pumpApp(tester);

    _marker(tester, storeMarkerId(1)).onTap!();
    await tester.pumpAndSettle();

    expect(find.text('Iki'), findsOneWidget);
    expect(find.text('Žirmūnų g. 64, Vilnius'), findsOneWidget);
    expect(find.text('Peržiūrėti kainas'), findsOneWidget);
  });

  testWidgets('after "Naudoti vietą" the user has a marker of its own', (tester) async {
    _adapter.reply('GET', _stores, body: {
      'items': [storeJson(1, 'Iki', 'Žirmūnų g. 64', distanceKm: 1.2)],
    });
    await _pumpApp(
      tester,
      location: FakeLocationService(const LocationResult.success(GeoPoint(54.69, 25.28))),
    );

    await tester.tap(find.text('Naudoti vietą'));
    await tester.pumpAndSettle();

    final you = _marker(tester, originMarkerId);
    expect(you.position, const LatLng(54.69, 25.28));
    expect(you.infoWindow.title, originTitle);
    expect(_map(tester).markers, hasLength(2));
    final sent = _adapter.requestsTo('GET', _stores).last.queryParameters;
    expect(sent['radiusKm'], inInclusiveRange(1, 50));
  });

  testWidgets('the radius slider still offers 1-50 km', (tester) async {
    await _pumpApp(
      tester,
      location: FakeLocationService(const LocationResult.success(GeoPoint(54.69, 25.28))),
    );
    await tester.tap(find.text('Naudoti vietą'));
    await tester.pumpAndSettle();

    final slider = tester.widget<Slider>(find.byType(Slider));
    expect((slider.min, slider.max), (1, 50));
  });

  testWidgets('a refused location keeps the city map', (tester) async {
    await _pumpApp(
      tester,
      location: FakeLocationService(const LocationResult.failure(LocationFailure.denied)),
    );

    await tester.tap(find.text('Naudoti vietą'));
    await tester.pumpAndSettle();

    expect(find.textContaining('Vietos leidimas neduotas'), findsOneWidget);
    expect(_map(tester).markers, hasLength(2));
  });
}
