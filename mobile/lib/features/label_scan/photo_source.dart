import 'dart:io';

import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:image_picker/image_picker.dart';

enum PhotoOrigin { camera, gallery }

/// A photo ready to send. [discard] removes the files the app made for it.
class PickedPhoto {
  PickedPhoto(this.bytes, this._discard);

  final Uint8List bytes;
  final Future<void> Function() _discard;

  Future<void> discard() => _discard();
}

/// The user refused the camera. The gallery and typing still work.
class CameraDeniedException implements Exception {
  const CameraDeniedException();
}

abstract class PhotoSource {
  /// Null when the user backed out without choosing a photo.
  Future<PickedPhoto?> take(PhotoOrigin origin);
}

/// The system camera and gallery. The camera permission is asked by the system
/// only at this moment, never when the app or the form opens.
class ImagePickerPhotoSource implements PhotoSource {
  ImagePickerPhotoSource([ImagePicker? picker]) : _picker = picker ?? ImagePicker();

  /// Plenty for reading a label, and far below the 5 MB the server accepts.
  static const double maxSide = 2048;
  static const int quality = 85;

  final ImagePicker _picker;

  @override
  Future<PickedPhoto?> take(PhotoOrigin origin) async {
    final XFile? file;
    try {
      file = await _picker.pickImage(
        source: origin == PhotoOrigin.camera ? ImageSource.camera : ImageSource.gallery,
        maxWidth: maxSide,
        maxHeight: maxSide,
        imageQuality: quality,
        requestFullMetadata: false,
      );
    } on PlatformException catch (e) {
      if (e.code == 'camera_access_denied') {
        throw const CameraDeniedException();
      }
      rethrow;
    }
    if (file == null) {
      return null;
    }
    final path = file.path;
    try {
      return PickedPhoto(await file.readAsBytes(), () => deletePickedCopies(path));
    } catch (_) {
      await deletePickedCopies(path);
      rethrow;
    }
  }
}

final RegExp _uuid = RegExp(r'^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}');

String _name(String path) => path.substring(path.lastIndexOf(RegExp(r'[/\\]')) + 1);

/// Deletes what the picker plugin created in the app's cache for [path]:
///
/// * `cache/scaled_<name>`: the scaled photo it returned;
/// * `cache/<uuid>/<name>`: its own copy of a gallery picture;
/// * `cache/<uuid>....jpg`: an unscaled camera shot.
///
/// Anything that does not look like one of these is left alone, so a picture of
/// the user's gallery can never be removed.
Future<void> deletePickedCopies(String path) async {
  try {
    final file = File(path);
    final name = _name(path);
    final folder = file.parent;

    if (_uuid.hasMatch(_name(folder.path))) {
      await _remove(file);
      await _removeIfEmpty(folder);
      return;
    }
    if (name.startsWith('scaled_')) {
      await _remove(file);
      final original = name.substring('scaled_'.length);
      await for (final entry in folder.list()) {
        if (entry is Directory && _uuid.hasMatch(_name(entry.path))) {
          final copy = File('${entry.path}${Platform.pathSeparator}$original');
          if (await copy.exists()) {
            await _remove(copy);
            await _removeIfEmpty(entry);
          }
        }
      }
      return;
    }
    if (_uuid.hasMatch(name)) {
      await _remove(file);
    }
  } on FileSystemException {
    // Best effort: the cache is also cleared by the system.
  }
}

Future<void> _remove(File file) async {
  if (await file.exists()) {
    await file.delete();
  }
}

Future<void> _removeIfEmpty(Directory folder) async {
  if (await folder.exists() && await folder.list().isEmpty) {
    await folder.delete();
  }
}

final photoSourceProvider = Provider<PhotoSource>((ref) => ImagePickerPhotoSource());
