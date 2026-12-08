import 'dart:math' as math;

import 'store_models.dart';

/// The area the map should show for a set of points. Independent of any map
/// package.
class MapArea {
  const MapArea({required this.southWest, required this.northEast});

  /// The smallest area holding every point; [points] must not be empty.
  factory MapArea.around(List<GeoPoint> points) {
    var south = points.first.latitude;
    var north = south;
    var west = points.first.longitude;
    var east = west;
    for (final p in points.skip(1)) {
      south = math.min(south, p.latitude);
      north = math.max(north, p.latitude);
      west = math.min(west, p.longitude);
      east = math.max(east, p.longitude);
    }
    return MapArea(southWest: GeoPoint(south, west), northEast: GeoPoint(north, east));
  }

  final GeoPoint southWest;
  final GeoPoint northEast;

  GeoPoint get center => GeoPoint(
        (southWest.latitude + northEast.latitude) / 2,
        (southWest.longitude + northEast.longitude) / 2,
      );

  /// One point, or points so close that fitting them would zoom in too far:
  /// show the [center] at a street-level zoom instead.
  bool get isTiny =>
      northEast.latitude - southWest.latitude < 0.005 &&
      northEast.longitude - southWest.longitude < 0.008;
}
