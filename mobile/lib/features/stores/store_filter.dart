import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'store_models.dart';

/// The chain a store belongs to: the first word of its name ("Maxima XX" and
/// "Maxima XXX" are both "Maxima").
String chainOf(StoreItem store) => store.name.trim().split(RegExp(r'\s+')).first;

/// The chains present in [stores], in alphabetical order.
List<String> chainsIn(List<StoreItem> stores) =>
    ({for (final s in stores) chainOf(s)}.toList()..sort());

const Map<String, String> _plainLetters = {
  'ą': 'a',
  'č': 'c',
  'ę': 'e',
  'ė': 'e',
  'į': 'i',
  'š': 's',
  'ų': 'u',
  'ū': 'u',
  'ž': 'z',
};

/// Lower case without Lithuanian diacritics, so "zirmunu" finds "Žirmūnų".
String foldText(String text) =>
    text.toLowerCase().split('').map((c) => _plainLetters[c] ?? c).join();

/// What the user narrowed the shown stores down to. It only hides stores that
/// were already loaded; the server is not asked again.
class StoreFilter {
  const StoreFilter({this.query = '', this.chains = const {}});

  final String query;
  final Set<String> chains;

  /// The chosen chains that exist among [stores]. A chain chosen in another
  /// city does not hide everything here.
  Set<String> chainsFor(List<StoreItem> stores) => chains.intersection({...chainsIn(stores)});

  bool isActiveFor(List<StoreItem> stores) =>
      query.trim().isNotEmpty || chainsFor(stores).isNotEmpty;

  List<StoreItem> apply(List<StoreItem> stores) {
    final wanted = foldText(query.trim());
    final selected = chainsFor(stores);
    return [
      for (final s in stores)
        if ((selected.isEmpty || selected.contains(chainOf(s))) &&
            (wanted.isEmpty || foldText('${s.name} ${s.address}').contains(wanted)))
          s,
    ];
  }
}

class StoreFilterController extends Notifier<StoreFilter> {
  @override
  StoreFilter build() => const StoreFilter();

  void setQuery(String query) => state = StoreFilter(query: query, chains: state.chains);

  void toggleChain(String chain) {
    final chains = {...state.chains};
    if (!chains.remove(chain)) {
      chains.add(chain);
    }
    state = StoreFilter(query: state.query, chains: chains);
  }

  void clear() => state = const StoreFilter();
}

final storeFilterProvider =
    NotifierProvider<StoreFilterController, StoreFilter>(StoreFilterController.new);
