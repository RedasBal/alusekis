import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:material_ui/material_ui.dart';

import 'label_repository.dart';
import 'label_scan_controller.dart';
import 'photo_source.dart';

const String scanFilledMessage =
    'Laukai užpildyti iš nuotraukos. Patikrinkite juos – išsaugoma tik paspaudus „Patvirtinti“.';
const String scanOfflineMessage = 'Be ryšio su serveriu atpažinimas negalimas.';

/// "Fotografuoti etiketę" and "Įkelti nuotrauką". It only reports what was
/// read; the form decides which fields to fill.
class LabelScanPanel extends ConsumerWidget {
  const LabelScanPanel({
    super.key,
    required this.form,
    required this.onReading,
    this.enabled = true,
    this.showReadProduct = false,
  });

  final String form;
  final void Function(LabelReading reading) onReading;

  /// False while the form itself is being sent.
  final bool enabled;

  /// For a form with a fixed product: shows which product the label names, so
  /// the user can see whether it is the same one.
  final bool showReadProduct;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final provider = labelScanControllerProvider(form);
    final state = ref.watch(provider);
    final controller = ref.read(provider.notifier);
    final theme = Theme.of(context);

    ref.listen<LabelScanState>(provider, (previous, next) {
      if (next.phase == ScanPhase.filled && previous?.phase != ScanPhase.filled) {
        onReading(next.reading!);
      }
    });

    final canScan = enabled && !state.busy && state.online == true;
    final reading = state.reading;
    final product = [
      ?reading?.name,
      if (reading?.volumeMl != null) '${reading!.volumeMl} ml',
    ].join(', ');

    return Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        Wrap(
          spacing: 8,
          runSpacing: 8,
          children: [
            OutlinedButton.icon(
              onPressed: canScan ? () => controller.scan(PhotoOrigin.camera) : null,
              icon: const Icon(Icons.photo_camera_outlined),
              label: const Text('Fotografuoti etiketę'),
            ),
            OutlinedButton.icon(
              onPressed: canScan ? () => controller.scan(PhotoOrigin.gallery) : null,
              icon: const Icon(Icons.photo_library_outlined),
              label: const Text('Įkelti nuotrauką'),
            ),
          ],
        ),
        if (state.phase == ScanPhase.sending) ...[
          const SizedBox(height: 8),
          const LinearProgressIndicator(),
          const SizedBox(height: 4),
          Row(
            children: [
              const Expanded(child: Text('Atpažįstama…')),
              TextButton(onPressed: controller.cancel, child: const Text('Atšaukti atpažinimą')),
            ],
          ),
        ],
        if (state.online == false) ...[
          const SizedBox(height: 4),
          Row(
            children: [
              const Expanded(child: Text(scanOfflineMessage)),
              TextButton(
                onPressed: controller.checkConnection,
                child: const Text('Tikrinti ryšį'),
              ),
            ],
          ),
        ],
        if (state.message != null || state.phase == ScanPhase.filled) ...[
          const SizedBox(height: 8),
          Semantics(
            liveRegion: true,
            child: Row(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Icon(
                  state.phase == ScanPhase.failed ? Icons.error_outline : Icons.info_outline,
                  size: 20,
                  color: state.phase == ScanPhase.failed
                      ? theme.colorScheme.error
                      : theme.colorScheme.primary,
                ),
                const SizedBox(width: 8),
                Expanded(child: Text(state.message ?? scanFilledMessage)),
              ],
            ),
          ),
          if (showReadProduct && product.isNotEmpty) Text('Etiketėje perskaityta: $product'),
        ],
        const SizedBox(height: 16),
      ],
    );
  }
}
