import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:material_ui/material_ui.dart';

import 'store_filter.dart';
import 'store_models.dart';

const String noFilteredStoresMessage = 'Pagal filtrą parduotuvių nerasta.';

/// The search field and chain buttons above the map or the list. [builder] gets
/// the stores that pass the filter.
class FilteredStores extends ConsumerStatefulWidget {
  const FilteredStores({super.key, required this.stores, required this.builder});

  final List<StoreItem> stores;
  final Widget Function(List<StoreItem> visible) builder;

  @override
  ConsumerState<FilteredStores> createState() => _FilteredStoresState();
}

class _FilteredStoresState extends ConsumerState<FilteredStores> {
  late final TextEditingController _query =
      TextEditingController(text: ref.read(storeFilterProvider).query);

  /// The search field is opened on demand, so the map keeps its space.
  late bool _searching = _query.text.isNotEmpty;

  @override
  void dispose() {
    _query.dispose();
    super.dispose();
  }

  void _clear() {
    _query.clear();
    setState(() => _searching = false);
    ref.read(storeFilterProvider.notifier).clear();
  }

  @override
  Widget build(BuildContext context) {
    final filter = ref.watch(storeFilterProvider);
    final controller = ref.read(storeFilterProvider.notifier);
    final selected = filter.chainsFor(widget.stores);
    final active = filter.isActiveFor(widget.stores);
    final visible = filter.apply(widget.stores);

    return Column(
      children: [
        if (_searching)
          Padding(
            padding: const EdgeInsets.fromLTRB(16, 8, 16, 0),
            child: TextField(
              controller: _query,
              autofocus: true,
              onChanged: controller.setQuery,
              textInputAction: TextInputAction.search,
              decoration: const InputDecoration(
                labelText: 'Ieškoti parduotuvės',
                prefixIcon: Icon(Icons.search),
                border: OutlineInputBorder(),
                isDense: true,
              ),
            ),
          ),
        SizedBox(
          height: 56,
          child: ListView(
            scrollDirection: Axis.horizontal,
            padding: const EdgeInsets.symmetric(horizontal: 16),
            children: [
              if (!_searching) ...[
                Center(
                  child: ActionChip(
                    avatar: const Icon(Icons.search),
                    label: const Text('Ieškoti'),
                    onPressed: () => setState(() => _searching = true),
                  ),
                ),
                const SizedBox(width: 8),
              ],
              if (active) ...[
                Center(
                  child: ActionChip(
                    avatar: const Icon(Icons.close),
                    label: Text('Išvalyti (${visible.length} iš ${widget.stores.length})'),
                    onPressed: _clear,
                  ),
                ),
                const SizedBox(width: 8),
              ],
              for (final chain in chainsIn(widget.stores)) ...[
                Center(
                  child: FilterChip(
                    label: Text(chain),
                    selected: selected.contains(chain),
                    onSelected: (_) => controller.toggleChain(chain),
                  ),
                ),
                const SizedBox(width: 8),
              ],
            ],
          ),
        ),
        Expanded(
          child: visible.isEmpty
              ? const Center(
                  child: SingleChildScrollView(
                    padding: EdgeInsets.all(16),
                    child: Text(noFilteredStoresMessage, textAlign: TextAlign.center),
                  ),
                )
              : widget.builder(visible),
        ),
      ],
    );
  }
}
