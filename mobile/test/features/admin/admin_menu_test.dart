import 'package:alusekis/app.dart';
import 'package:alusekis/core/api/api_client.dart';
import 'package:alusekis/core/router/app_router.dart';
import 'package:alusekis/core/router/routes.dart';
import 'package:alusekis/core/storage/app_preferences.dart';
import 'package:alusekis/core/storage/session_storage.dart';
import 'package:alusekis/features/admin/admin_screen.dart';
import 'package:alusekis/features/stores/map_provider.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:material_ui/material_ui.dart';
import 'package:shared_preferences/shared_preferences.dart';

import '../../support/fakes.dart';

/// "Administravimas" for the three roles: guest, user and administrator.
late FakeApiAdapter _adapter;

Future<void> _pumpApp(WidgetTester tester, {String? role}) async {
  tester.view.physicalSize = const Size(800, 2400);
  tester.view.devicePixelRatio = 1;
  addTearDown(tester.view.reset);
  SharedPreferences.setMockInitialValues({'age_confirmed': true});
  final prefs = AppPreferences(await SharedPreferences.getInstance());
  if (role != null) {
    _adapter.reply('GET', '/api/v1/auth/me', body: meResponse(role: role));
  }
  await tester.pumpWidget(
    ProviderScope(
      overrides: [
        appPreferencesProvider.overrideWithValue(prefs),
        sessionStorageProvider.overrideWithValue(
          InMemorySessionStorage(role == null ? null : 'stored'),
        ),
        httpClientAdapterProvider.overrideWithValue(_adapter),
        mapProviderProvider.overrideWithValue(const FakeMapProvider()),
      ],
      child: const AlusekisApp(),
    ),
  );
  await tester.pumpAndSettle();
}

Future<void> _openAccount(WidgetTester tester) async {
  await tester.tap(find.text('Paskyra').last);
  await tester.pumpAndSettle();
}

Future<void> _goTo(WidgetTester tester, String route) async {
  ProviderScope.containerOf(tester.element(find.byType(AlusekisApp)))
      .read(routerProvider)
      .go(route);
  await tester.pumpAndSettle();
}

void main() {
  setUp(() {
    _adapter = FakeApiAdapter();
    scriptStoreReplies(_adapter);
  });

  testWidgets('a guest sees no "Administravimas"', (tester) async {
    await _pumpApp(tester);
    await _openAccount(tester);

    expect(find.text('Prisijungti'), findsOneWidget);
    expect(find.text('Administravimas'), findsNothing);
  });

  testWidgets('a user sees no "Administravimas"', (tester) async {
    await _pumpApp(tester, role: 'User');
    await _openAccount(tester);

    expect(find.text('Atsijungti'), findsOneWidget);
    expect(find.text('Administravimas'), findsNothing);
  });

  testWidgets('an administrator sees it, with the two sections', (tester) async {
    _adapter.reply(
      'GET',
      '/api/v1/admin/reports',
      body: {'items': <Object>[], 'total': 0, 'page': 1, 'pageSize': 20},
    );
    await _pumpApp(tester, role: 'Admin');
    await _openAccount(tester);

    await tester.tap(find.text('Administravimas'));
    await tester.pumpAndSettle();
    expect(find.text('Katalogas'), findsOneWidget);
    expect(find.text('Pranešimai'), findsOneWidget);

    await tester.tap(find.text('Katalogas'));
    await tester.pumpAndSettle();
    expect(find.widgetWithText(ListTile, 'Parduotuvės'), findsOneWidget);
    expect(find.widgetWithText(ListTile, 'Produktai'), findsOneWidget);

    await tester.tap(find.byTooltip('Atgal'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Pranešimai'));
    await tester.pumpAndSettle();
    expect(find.text('Naujų pranešimų nėra.'), findsOneWidget);
  });

  testWidgets('after signing out the menu is gone', (tester) async {
    _adapter.reply('POST', '/api/v1/auth/logout', status: 204);
    await _pumpApp(tester, role: 'Admin');
    await _openAccount(tester);
    expect(find.text('Administravimas'), findsOneWidget);

    await tester.tap(find.text('Atsijungti'));
    await tester.pumpAndSettle();

    expect(find.text('Administravimas'), findsNothing);
  });

  for (final role in [null, 'User']) {
    testWidgets('${role ?? 'a guest'}: an admin address shows only the explanation', (tester) async {
      await _pumpApp(tester, role: role);

      for (final route in [
        Routes.admin,
        Routes.adminCatalog,
        Routes.adminReports,
        Routes.adminReport(5),
        Routes.adminList('stores'),
        Routes.adminNewItem('products'),
        Routes.adminItem('stores', 5),
      ]) {
        await _goTo(tester, route);

        expect(find.text(adminOnlyMessage), findsOneWidget);
        expect(find.text('Katalogas'), route == Routes.adminCatalog ? findsOneWidget : findsNothing);
        expect(find.widgetWithText(ListTile, 'Produktai'), findsNothing);
        expect(_adapter.requests.where((r) => r.path.contains('/admin/')), isEmpty);
      }
    });
  }
}
