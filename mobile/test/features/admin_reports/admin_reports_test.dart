import 'package:alusekis/app.dart';
import 'package:alusekis/core/api/api_client.dart';
import 'package:alusekis/core/router/app_router.dart';
import 'package:alusekis/core/router/routes.dart';
import 'package:alusekis/core/storage/app_preferences.dart';
import 'package:alusekis/core/storage/session_storage.dart';
import 'package:alusekis/core/utils/price_format.dart';
import 'package:alusekis/features/admin_reports/admin_report_controller.dart';
import 'package:alusekis/features/admin_reports/admin_report_screen.dart';
import 'package:alusekis/features/stores/map_provider.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:material_ui/material_ui.dart';
import 'package:shared_preferences/shared_preferences.dart';

import '../../support/fakes.dart';

const _list = '/api/v1/admin/reports';
const _one = '/api/v1/admin/reports/5';
const _decision = '/api/v1/admin/reports/5/decision';

late FakeApiAdapter _adapter;

Map<String, Object?> _report({String status = 'New', int version = 0, Map<String, Object>? decision}) => {
      'id': 5,
      'status': status,
      'reason': 'WrongPrice',
      'comment': 'Lentynoje kita kaina',
      'submittedAt': '2026-11-24T10:30:00Z',
      'version': version,
      'price': {
        'priceEntryId': 11,
        'priceCents': 149,
        'observedAt': '2026-11-22T10:30:00Z',
        'status': status == 'Confirmed' ? 'Rejected' : 'Approved',
      },
      'product': {'id': 7, 'name': 'Švyturys Ekstra', 'brand': 'Švyturys', 'volumeMl': 500},
      'store': {'id': 1, 'name': 'Iki', 'address': 'Žirmūnų g. 64'},
      'decision': decision,
    };

Map<String, Object?> _decided(String status) => _report(
      status: status,
      version: 1,
      decision: {
        'status': status,
        'comment': 'Patikrinta',
        'adminUserId': 2,
        'decidedAt': '2026-11-25T08:00:00Z',
      },
    );

Map<String, Object> _page(List<Object?> items, {int? total}) =>
    {'items': items, 'total': total ?? items.length, 'page': 1, 'pageSize': 20};

/// The app, signed in as an administrator, on the list of reports.
Future<void> _openList(WidgetTester tester) async {
  tester.view.physicalSize = const Size(800, 2400);
  tester.view.devicePixelRatio = 1;
  addTearDown(tester.view.reset);
  SharedPreferences.setMockInitialValues({'age_confirmed': true});
  final prefs = AppPreferences(await SharedPreferences.getInstance());
  _adapter.reply('GET', '/api/v1/auth/me', body: meResponse(role: 'Admin'));
  await tester.pumpWidget(
    ProviderScope(
      overrides: [
        appPreferencesProvider.overrideWithValue(prefs),
        sessionStorageProvider.overrideWithValue(InMemorySessionStorage('stored')),
        httpClientAdapterProvider.overrideWithValue(_adapter),
        mapProviderProvider.overrideWithValue(const FakeMapProvider()),
      ],
      child: const AlusekisApp(),
    ),
  );
  await tester.pumpAndSettle();
  ProviderScope.containerOf(tester.element(find.byType(AlusekisApp)))
      .read(routerProvider)
      .go(Routes.adminReports);
  await tester.pumpAndSettle();
}

Future<void> _openReport(WidgetTester tester) async {
  await _openList(tester);
  await tester.tap(find.text('Švyturys Ekstra, 500 ml'));
  await tester.pumpAndSettle();
}

Future<void> _tap(WidgetTester tester, Finder finder) async {
  await tester.tap(finder);
  await tester.pumpAndSettle();
}

Finder _inDialog(String text) =>
    find.descendant(of: find.byType(AlertDialog), matching: find.text(text));

Finder _confirmButton() => find.widgetWithText(FilledButton, 'Patvirtinti');
Finder _rejectButton() => find.widgetWithText(OutlinedButton, 'Atmesti');

void main() {
  setUp(() {
    _adapter = FakeApiAdapter();
    scriptStoreReplies(_adapter);
  });

  testWidgets('the list asks for new reports first and filters by the other states', (tester) async {
    _adapter.reply('GET', _list, body: _page([_report()]));
    _adapter.reply('GET', _list, body: _page([]));
    await _openList(tester);

    expect(find.text('Švyturys Ekstra, 500 ml'), findsOneWidget);
    expect(find.textContaining('Neteisinga kaina'), findsOneWidget);
    for (final label in ['Naujas', 'Patvirtintas', 'Atmestas']) {
      expect(find.widgetWithText(ChoiceChip, label), findsOneWidget);
    }

    await _tap(tester, find.widgetWithText(ChoiceChip, 'Patvirtintas'));
    expect(find.text('Patvirtintų pranešimų nėra.'), findsOneWidget);
    await _tap(tester, find.widgetWithText(ChoiceChip, 'Atmestas'));
    expect(find.text('Atmestų pranešimų nėra.'), findsOneWidget);

    expect(
      _adapter.requestsTo('GET', _list).map((r) => r.queryParameters['status']),
      ['New', 'Confirmed', 'Rejected'],
    );
  });

  testWidgets('a failed list is explained and can be retried', (tester) async {
    _adapter.replyError('GET', _list, 500, 'internal_error');
    _adapter.reply('GET', _list, body: _page([_report()]));
    await _openList(tester);

    expect(find.textContaining('netikėta klaida'), findsOneWidget);
    await _tap(tester, find.text('Bandyti dar kartą'));

    expect(find.text('Švyturys Ekstra, 500 ml'), findsOneWidget);
  });

  testWidgets('"Rodyti daugiau" asks for the next page', (tester) async {
    _adapter.reply('GET', _list, body: _page([_report()], total: 2));
    _adapter.reply('GET', _list, body: _page([{..._report(), 'id': 6}], total: 2));
    await _openList(tester);

    await _tap(tester, find.text('Rodyti daugiau'));

    expect(_adapter.requestsTo('GET', _list).last.queryParameters['page'], 2);
    expect(find.text('Švyturys Ekstra, 500 ml'), findsNWidgets(2));
    expect(find.text('Rodyti daugiau'), findsNothing);
  });

  testWidgets('the detail shows everything the decision needs', (tester) async {
    _adapter.reply('GET', _list, body: _page([_report()]));
    _adapter.reply('GET', _one, body: _report());
    await _openReport(tester);

    for (final text in [
      'Švyturys Ekstra',
      '500 ml',
      'Iki, Žirmūnų g. 64',
      formatPrice(149),
      'Neteisinga kaina',
      'Lentynoje kita kaina',
      '2026-11-24 12:30', // Vilnius time
    ]) {
      expect(find.text(text), findsOneWidget, reason: text);
    }
  });

  testWidgets('without a comment nothing is asked or sent', (tester) async {
    _adapter.reply('GET', _list, body: _page([_report()]));
    _adapter.reply('GET', _one, body: _report());
    await _openReport(tester);

    await _tap(tester, _confirmButton());

    expect(find.text(decisionCommentRequiredMessage), findsOneWidget);
    expect(find.byType(AlertDialog), findsNothing);
    expect(_adapter.requestsTo('POST', _decision), isEmpty);
  });

  testWidgets('the dialog names the price and the consequence; cancelling sends nothing',
      (tester) async {
    _adapter.reply('GET', _list, body: _page([_report()]));
    _adapter.reply('GET', _one, body: _report());
    await _openReport(tester);
    await tester.enterText(find.byType(TextField), 'Patikrinta');

    await _tap(tester, _confirmButton());

    expect(_inDialog('Švyturys Ekstra, 500 ml · Iki · ${formatPrice(149)}'), findsOneWidget);
    expect(_inDialog(confirmConsequence), findsOneWidget);
    await _tap(tester, _inDialog('Atšaukti'));
    expect(_adapter.requestsTo('POST', _decision), isEmpty);
  });

  for (final (status, label, consequence) in [
    ('Confirmed', 'Patvirtinti', confirmConsequence),
    ('Rejected', 'Atmesti', rejectConsequence),
  ]) {
    testWidgets('"$label" sends the comment and the version, then shows the decision',
        (tester) async {
      _adapter.reply('GET', _list, body: _page([_report(version: 3)]));
      _adapter.reply('GET', _one, body: _report(version: 3));
      _adapter.reply('POST', _decision, body: _decided(status));
      await _openReport(tester);
      await tester.enterText(find.byType(TextField), '  Patikrinta  ');

      await _tap(tester, status == 'Confirmed' ? _confirmButton() : _rejectButton());
      expect(_inDialog(consequence), findsOneWidget);
      await _tap(tester, _inDialog(label));

      final sent = _adapter.requestsTo('POST', _decision).single.data as Map<String, dynamic>;
      expect(sent, {'status': status, 'comment': 'Patikrinta', 'version': 3});
      expect(find.text(decisionSavedMessage), findsOneWidget);
      expect(find.text('Sprendimo komentaras'), findsOneWidget);
      expect(find.byType(TextField), findsNothing); // decided once: no second decision
      expect(_adapter.requestsTo('GET', _list), hasLength(2)); // the list was refreshed
    });
  }

  testWidgets('a 409 is explained and "Atnaujinti" loads the current report', (tester) async {
    _adapter.reply('GET', _list, body: _page([_report()]));
    _adapter.reply('GET', _one, body: _report());
    _adapter.reply('GET', _one, body: _decided('Rejected'));
    _adapter.replyError('POST', _decision, 409, 'report_changed');
    await _openReport(tester);
    await tester.enterText(find.byType(TextField), 'Patikrinta');
    await _tap(tester, _confirmButton());
    await _tap(tester, _inDialog('Patvirtinti'));

    expect(find.text(decisionConflictMessage), findsOneWidget);
    expect(find.text(decisionSavedMessage), findsNothing);
    expect(_confirmButton(), findsNothing);

    await _tap(tester, find.text('Atnaujinti'));

    expect(find.text(decisionConflictMessage), findsNothing);
    expect(find.text('Atmestas'), findsNWidgets(2)); // state and decision
  });

  testWidgets('a lost connection does not claim that the decision was or was not saved',
      (tester) async {
    _adapter.reply('GET', _list, body: _page([_report()]));
    _adapter.reply('GET', _one, body: _report());
    _adapter.replaceWithOffline('POST', _decision);
    await _openReport(tester);
    await tester.enterText(find.byType(TextField), 'Patikrinta');
    await _tap(tester, _rejectButton());
    await _tap(tester, _inDialog('Atmesti'));

    expect(find.text(decisionUnknownOutcomeMessage), findsOneWidget);
    expect(find.text('Atnaujinti'), findsOneWidget);
  });
}
