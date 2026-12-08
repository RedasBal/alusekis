import 'package:google_maps_flutter/google_maps_flutter.dart';
import 'package:material_ui/material_ui.dart';

import 'map_camera.dart';
import 'map_provider.dart';
import 'store_models.dart';

/// [MapProvider] backed by Google Maps. The Android API key is put into the
/// manifest by the build (see `android/app/build.gradle.kts`).
class GoogleMapsProvider implements MapProvider {
  const GoogleMapsProvider();

  @override
  Widget build(
    BuildContext context, {
    required List<StoreItem> stores,
    required void Function(StoreItem store) onStoreTap,
    GeoPoint? origin,
  }) {
    final located = stores.where((s) => s.hasLocation).toList();
    final points = [
      for (final s in located) GeoPoint(s.latitude!, s.longitude!),
      ?origin,
    ];

    if (points.isEmpty) {
      return const Center(child: Text('Šių parduotuvių žemėlapyje parodyti negalima.'));
    }

    return _StoresMap(
      // A new result set starts a new camera.
      key: ValueKey(
        Object.hashAll([
          for (final s in located) s.id,
          origin?.latitude,
          origin?.longitude,
        ]),
      ),
      area: MapArea.around(points),
    );
  }
}

/// Zoom when there is only one place to show.
const double streetZoom = 15;

/// Google's standard map is light; this darkens it for the dark theme.
const String darkMapStyle = '''
[
  {"elementType": "geometry", "stylers": [{"color": "#242f3e"}]},
  {"elementType": "labels.text.stroke", "stylers": [{"color": "#242f3e"}]},
  {"elementType": "labels.text.fill", "stylers": [{"color": "#b0b8c4"}]},
  {"featureType": "road", "elementType": "geometry", "stylers": [{"color": "#38414e"}]},
  {"featureType": "road.highway", "elementType": "geometry", "stylers": [{"color": "#746855"}]},
  {"featureType": "water", "elementType": "geometry", "stylers": [{"color": "#17263c"}]}
]
''';

class _StoresMap extends StatelessWidget {
  const _StoresMap({super.key, required this.area});

  final MapArea area;

  static LatLng _latLng(GeoPoint p) => LatLng(p.latitude, p.longitude);

  Future<void> _fit(GoogleMapController controller) => controller.moveCamera(
        area.isTiny
            ? CameraUpdate.newLatLngZoom(_latLng(area.center), streetZoom)
            : CameraUpdate.newLatLngBounds(
                LatLngBounds(
                  southwest: _latLng(area.southWest),
                  northeast: _latLng(area.northEast),
                ),
                64,
              ),
      );

  @override
  Widget build(BuildContext context) {
    final dark = Theme.of(context).brightness == Brightness.dark;
    return GoogleMap(
      initialCameraPosition: CameraPosition(target: _latLng(area.center), zoom: 11),
      style: dark ? darkMapStyle : null,
      minMaxZoomPreference: const MinMaxZoomPreference(3, 18),
      mapToolbarEnabled: false,
      // The map has its size only after the first frame.
      onMapCreated: (controller) => WidgetsBinding.instance.addPostFrameCallback(
        (_) => _fit(controller),
      ),
    );
  }
}
