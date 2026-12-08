import 'package:alusekis/features/stores/google_maps_provider.dart';
import 'package:alusekis/features/stores/map_camera.dart';
import 'package:alusekis/features/stores/store_models.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:google_maps_flutter/google_maps_flutter.dart';
import 'package:material_ui/material_ui.dart';

const _stores = [
  StoreItem(
    id: 1,
    name: 'Iki',
    address: 'Žirmūnų g. 64',
    cityName: 'Vilnius',
    latitude: 54.72,
    longitude: 25.30,
  ),
  StoreItem(
    id: 2,
    name: 'Maxima XX',
    address: 'Ukmergės g. 282',
    cityName: 'Vilnius',
    latitude: 54.74,
    longitude: 25.23,
  ),
];

Future<void> _pump(
  WidgetTester tester, {
  List<StoreItem> stores = _stores,
  Brightness brightness = Brightness.light,
}) =>
    tester.pumpWidget(
      MaterialApp(
        theme: ThemeData(brightness: brightness),
        home: Scaffold(
          body: Builder(
            builder: (context) => const GoogleMapsProvider().build(
              context,
              stores: stores,
              onStoreTap: (_) {},
            ),
          ),
        ),
      ),
    );

GoogleMap _map(WidgetTester tester) => tester.widget<GoogleMap>(find.byType(GoogleMap));

void main() {
  test('the area holds every point and its middle', () {
    final area = MapArea.around(const [GeoPoint(54.72, 25.30), GeoPoint(54.74, 25.23)]);

    expect((area.southWest.latitude, area.southWest.longitude), (54.72, 25.23));
    expect((area.northEast.latitude, area.northEast.longitude), (54.74, 25.30));
    expect(area.center.latitude, closeTo(54.73, 1e-9));
    expect(area.isTiny, isFalse);
    expect(MapArea.around(const [GeoPoint(54.72, 25.30)]).isTiny, isTrue);
  });

  testWidgets('the map starts in the middle of the stores, light in the light theme',
      (tester) async {
    await _pump(tester);

    final target = _map(tester).initialCameraPosition.target;
    expect(target.latitude, closeTo(54.73, 1e-6));
    expect(target.longitude, closeTo(25.265, 1e-6));
    expect(_map(tester).style, isNull);
  });

  testWidgets('the map is dark in the dark theme', (tester) async {
    await _pump(tester, brightness: Brightness.dark);

    expect(_map(tester).style, darkMapStyle);
  });

  testWidgets('without any coordinates there is a message instead of a map', (tester) async {
    await _pump(
      tester,
      stores: const [StoreItem(id: 3, name: 'X', address: 'Y', cityName: 'Vilnius')],
    );

    expect(find.byType(GoogleMap), findsNothing);
    expect(find.text('Šių parduotuvių žemėlapyje parodyti negalima.'), findsOneWidget);
  });
}
