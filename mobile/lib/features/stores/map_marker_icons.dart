import 'dart:ui' as ui;

import 'package:google_maps_flutter/google_maps_flutter.dart';
import 'package:material_ui/material_ui.dart';

import '../../core/theme/app_theme.dart';

/// The two marker pictures. They differ by shape and symbol, not only by
/// colour: a store is a circle with a shop, the user a rounded square with a
/// crosshair. Each is [minTapTarget] wide, so it is easy to tap.
class MapMarkerIcons {
  const MapMarkerIcons({required this.store, required this.origin});

  final BitmapDescriptor store;
  final BitmapDescriptor origin;

  static Future<MapMarkerIcons> draw(ColorScheme scheme, double pixelRatio) async =>
      MapMarkerIcons(
        store: await _draw(
          Icons.storefront,
          fill: scheme.primaryContainer,
          line: scheme.onPrimaryContainer,
          cornerRadius: 20, // half of the side: a circle
          side: 40,
          pixelRatio: pixelRatio,
        ),
        origin: await _draw(
          Icons.my_location,
          fill: scheme.tertiaryContainer,
          line: scheme.onTertiaryContainer,
          cornerRadius: 10,
          side: 36,
          pixelRatio: pixelRatio,
        ),
      );

  static Future<BitmapDescriptor> _draw(
    IconData icon, {
    required Color fill,
    required Color line,
    required double side,
    required double cornerRadius,
    required double pixelRatio,
  }) async {
    final recorder = ui.PictureRecorder();
    final canvas = Canvas(recorder)..scale(pixelRatio);
    final shape = RRect.fromRectAndRadius(
      Rect.fromCenter(
        center: const Offset(minTapTarget / 2, minTapTarget / 2),
        width: side,
        height: side,
      ),
      Radius.circular(cornerRadius),
    );
    canvas.drawRRect(shape, Paint()..color = fill);
    canvas.drawRRect(
      shape,
      Paint()
        ..color = line
        ..style = PaintingStyle.stroke
        ..strokeWidth = 2,
    );

    final symbol = TextPainter(
      text: TextSpan(
        text: String.fromCharCode(icon.codePoint),
        style: TextStyle(
          fontFamily: icon.fontFamily,
          package: icon.fontPackage,
          fontSize: 24,
          color: line,
        ),
      ),
      textDirection: TextDirection.ltr,
    )..layout();
    symbol.paint(
      canvas,
      Offset((minTapTarget - symbol.width) / 2, (minTapTarget - symbol.height) / 2),
    );
    symbol.dispose();

    final picture = recorder.endRecording();
    final pixels = (minTapTarget * pixelRatio).round();
    final image = await picture.toImage(pixels, pixels);
    final data = await image.toByteData(format: ui.ImageByteFormat.png);
    image.dispose();
    picture.dispose();
    return BitmapDescriptor.bytes(
      data!.buffer.asUint8List(),
      width: minTapTarget,
      height: minTapTarget,
    );
  }
}
