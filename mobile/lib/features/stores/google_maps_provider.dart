import 'package:google_maps_flutter/google_maps_flutter.dart';
import 'package:material_ui/material_ui.dart';

import 'map_camera.dart';
import 'map_marker_icons.dart';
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
      stores: located,
      origin: origin,
      onStoreTap: onStoreTap,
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

/// Marker id of the user's own position.
const MarkerId originMarkerId = MarkerId('origin');

MarkerId storeMarkerId(int storeId) => MarkerId('store-$storeId');

const String originTitle = 'Jūsų vieta';

class _StoresMap extends StatefulWidget {
  const _StoresMap({
    super.key,
    required this.area,
    required this.stores,
    required this.onStoreTap,
    this.origin,
  });

  final MapArea area;

  /// Only stores that have coordinates.
  final List<StoreItem> stores;
  final void Function(StoreItem store) onStoreTap;
  final GeoPoint? origin;

  @override
  State<_StoresMap> createState() => _StoresMapState();
}

class _StoresMapState extends State<_StoresMap> {
  /// Null until drawn; the map shows its standard pins meanwhile.
  MapMarkerIcons? _icons;
  ColorScheme? _drawnFor;

  static LatLng _latLng(GeoPoint p) => LatLng(p.latitude, p.longitude);

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    final scheme = Theme.of(context).colorScheme;
    if (scheme != _drawnFor) {
      _drawnFor = scheme; // first build, or the theme changed
      MapMarkerIcons.draw(scheme, MediaQuery.devicePixelRatioOf(context)).then((icons) {
        if (mounted && scheme == _drawnFor) {
          setState(() => _icons = icons);
        }
      });
    }
  }

  Future<void> _fit(GoogleMapController controller) async {
    if (!mounted) {
      return;
    }
    final area = widget.area;
    await controller.moveCamera(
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
  }

  Set<Marker> _markers() {
    final icons = _icons;
    final origin = widget.origin;
    return {
      for (final store in widget.stores)
        Marker(
          markerId: storeMarkerId(store.id),
          position: LatLng(store.latitude!, store.longitude!),
          icon: icons?.store ?? BitmapDescriptor.defaultMarker,
          anchor: const Offset(0.5, 0.5),
          // Read out by the screen reader; a tap opens the app's own sheet.
          infoWindow: InfoWindow(title: store.name, snippet: store.address),
          consumeTapEvents: true,
          onTap: () => widget.onStoreTap(store),
        ),
      if (origin != null)
        Marker(
          markerId: originMarkerId,
          position: _latLng(origin),
          icon: icons?.origin ??
              BitmapDescriptor.defaultMarkerWithHue(BitmapDescriptor.hueAzure),
          anchor: const Offset(0.5, 0.5),
          infoWindow: const InfoWindow(title: originTitle),
          zIndexInt: 1,
        ),
    };
  }

  @override
  Widget build(BuildContext context) {
    final dark = Theme.of(context).brightness == Brightness.dark;
    return GoogleMap(
      initialCameraPosition: CameraPosition(target: _latLng(widget.area.center), zoom: 11),
      style: dark ? darkMapStyle : null,
      markers: _markers(),
      minMaxZoomPreference: const MinMaxZoomPreference(3, 18),
      mapToolbarEnabled: false,
      // The map has its size only after the first frame.
      onMapCreated: (controller) => WidgetsBinding.instance.addPostFrameCallback(
        (_) => _fit(controller),
      ),
    );
  }
}
