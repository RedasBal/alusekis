/// What the administrator manages. The enum name is the server path and the route segment.
enum CatalogKind {
  stores(
    title: 'Parduotuvės',
    addLabel: 'Pridėti parduotuvę',
    newTitle: 'Nauja parduotuvė',
    editTitle: 'Parduotuvė',
    searchLabel: 'Ieškoti pagal pavadinimą, adresą ar miestą',
    emptyMessage: 'Parduotuvių nerasta.',
    archiveQuestion: 'Archyvuoti parduotuvę?',
    existsMessage:
        'Tokia parduotuvė šiame mieste jau yra (galbūt archyvuota). Pakeiskite pavadinimą arba adresą.',
  ),
  products(
    title: 'Produktai',
    addLabel: 'Pridėti produktą',
    newTitle: 'Naujas produktas',
    editTitle: 'Produktas',
    searchLabel: 'Ieškoti pagal pavadinimą',
    emptyMessage: 'Produktų nerasta.',
    archiveQuestion: 'Archyvuoti produktą?',
    existsMessage:
        'Toks produktas su šia talpa jau yra (galbūt archyvuotas). Pakeiskite pavadinimą arba talpą.',
  );

  const CatalogKind({
    required this.title,
    required this.addLabel,
    required this.newTitle,
    required this.editTitle,
    required this.searchLabel,
    required this.emptyMessage,
    required this.archiveQuestion,
    required this.existsMessage,
  });

  final String title;
  final String addLabel;
  final String newTitle;
  final String editTitle;
  final String searchLabel;
  final String emptyMessage;
  final String archiveQuestion;
  final String existsMessage;

  List<CatalogField> get fields => this == stores ? _storeFields : _productFields;
}

enum CatalogFieldType { text, decimal, integer, city }

/// One form field: its label, limits and the server error code that belongs to it.
class CatalogField {
  const CatalogField(
    this.key, {
    required this.label,
    required this.errorCode,
    required this.invalidMessage,
    this.type = CatalogFieldType.text,
    this.required = true,
    this.minLength = 1,
    this.maxLength,
    this.min,
    this.max,
  });

  final String key;
  final String label;
  final String errorCode;

  /// Shown next to the field when the value is missing or wrong.
  final String invalidMessage;
  final CatalogFieldType type;
  final bool required;
  final int minLength;
  final int? maxLength;
  final num? min;
  final num? max;

  /// The value as the server expects it; null when [raw] is not acceptable.
  /// An empty optional field is returned as an empty string.
  Object? parse(String raw) {
    final text = raw.trim();
    if (text.isEmpty) {
      return required ? null : '';
    }
    switch (type) {
      case CatalogFieldType.text:
        return text.length < minLength || (maxLength != null && text.length > maxLength!)
            ? null
            : text;
      case CatalogFieldType.decimal:
        final value = double.tryParse(text.replaceAll(',', '.'));
        return value == null || !value.isFinite || !_inRange(value) ? null : value;
      case CatalogFieldType.integer:
      case CatalogFieldType.city:
        final value = int.tryParse(text);
        return value == null || !_inRange(value) ? null : value;
    }
  }

  bool _inRange(num value) => (min == null || value >= min!) && (max == null || value <= max!);
}

const _storeFields = [
  CatalogField(
    'name',
    label: 'Pavadinimas',
    errorCode: 'name_invalid',
    invalidMessage: 'Įveskite pavadinimą (iki 150 simbolių).',
    maxLength: 150,
  ),
  CatalogField(
    'address',
    label: 'Adresas',
    errorCode: 'address_invalid',
    invalidMessage: 'Įveskite adresą (iki 250 simbolių).',
    maxLength: 250,
  ),
  CatalogField(
    'cityId',
    label: 'Miestas',
    errorCode: 'city_invalid',
    invalidMessage: 'Pasirinkite miestą.',
    type: CatalogFieldType.city,
  ),
  CatalogField(
    'latitude',
    label: 'Platuma',
    errorCode: 'latitude_invalid',
    invalidMessage: 'Įveskite platumą nuo -90 iki 90, pvz. 54,7117.',
    type: CatalogFieldType.decimal,
    min: -90,
    max: 90,
  ),
  CatalogField(
    'longitude',
    label: 'Ilguma',
    errorCode: 'longitude_invalid',
    invalidMessage: 'Įveskite ilgumą nuo -180 iki 180, pvz. 25,2827.',
    type: CatalogFieldType.decimal,
    min: -180,
    max: 180,
  ),
];

const _productFields = [
  CatalogField(
    'name',
    label: 'Pavadinimas',
    errorCode: 'name_invalid',
    invalidMessage: 'Pavadinimas turi būti 2–150 simbolių.',
    minLength: 2,
    maxLength: 150,
  ),
  CatalogField(
    'brand',
    label: 'Prekės ženklas',
    errorCode: 'brand_invalid',
    invalidMessage: 'Prekės ženklas negali būti ilgesnis nei 100 simbolių.',
    required: false,
    maxLength: 100,
  ),
  CatalogField(
    'volumeMl',
    label: 'Talpa (ml)',
    errorCode: 'volume_invalid',
    invalidMessage: 'Įveskite talpą sveikais mililitrais nuo 1 iki 50000.',
    type: CatalogFieldType.integer,
    min: 1,
    max: 50000,
  ),
];

/// A store or a product as the administrator sees it.
class CatalogItem {
  const CatalogItem({
    required this.id,
    required this.title,
    required this.subtitle,
    required this.version,
    required this.archived,
    required this.values,
  });

  factory CatalogItem.fromJson(CatalogKind kind, Map<String, dynamic> json) {
    final name = json['name'] as String;
    final String title;
    final String subtitle;
    final Map<String, String> values;
    if (kind == CatalogKind.stores) {
      final city = json['city'] as Map<String, dynamic>;
      title = name;
      subtitle = '${json['address']}, ${city['name']}';
      values = {
        'name': name,
        'address': json['address'] as String,
        'cityId': '${city['id']}',
        'latitude': '${json['latitude'] ?? ''}',
        'longitude': '${json['longitude'] ?? ''}',
      };
    } else {
      final brand = json['brand'] as String?;
      title = '$name, ${json['volumeMl']} ml';
      subtitle = brand ?? '';
      values = {'name': name, 'brand': brand ?? '', 'volumeMl': '${json['volumeMl']}'};
    }
    return CatalogItem(
      id: (json['id'] as num).toInt(),
      title: title,
      subtitle: subtitle,
      version: (json['version'] as num).toInt(),
      archived: json['archivedAt'] != null,
      values: values,
    );
  }

  final int id;
  final String title;
  final String subtitle;

  /// Sent back with a change, so a change based on outdated data is refused.
  final int version;
  final bool archived;

  /// Form values by field key.
  final Map<String, String> values;
}

/// What a merge would do, as the server sees it right now.
class MergePreview {
  const MergePreview({
    required this.sourceId,
    required this.sourceTitle,
    required this.sourceVersion,
    required this.targetId,
    required this.targetTitle,
    required this.targetVersion,
    required this.priceCount,
  });

  factory MergePreview.fromJson(Map<String, dynamic> json) {
    final source = json['source'] as Map<String, dynamic>;
    final target = json['target'] as Map<String, dynamic>;
    return MergePreview(
      sourceId: (source['id'] as num).toInt(),
      sourceTitle: source['title'] as String,
      sourceVersion: (source['version'] as num).toInt(),
      targetId: (target['id'] as num).toInt(),
      targetTitle: target['title'] as String,
      targetVersion: (target['version'] as num).toInt(),
      priceCount: (json['priceCount'] as num).toInt(),
    );
  }

  final int sourceId;
  final String sourceTitle;
  final int sourceVersion;
  final int targetId;
  final String targetTitle;
  final int targetVersion;

  /// How many price entries move.
  final int priceCount;
}

class CatalogPage {
  const CatalogPage({required this.items, required this.total});

  final List<CatalogItem> items;
  final int total;
}
