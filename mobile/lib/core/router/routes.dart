abstract final class Routes {
  static const stores = '/stores';
  static String storePrices(int storeId) => '/stores/$storeId/prices';

  /// Price comparison of one product; opened from the search and from a store's prices.
  static String productPrices(int productId) => '/products/$productId/prices';

  /// Sign-in outside the tabs, so any screen can send the user there and get
  /// them back afterwards (e.g. before submitting a price).
  static const signIn = '/login';

  /// "Atnaujinti kainą" for one product in one store.
  static String submitPrice(int productId, int storeId) =>
      '/products/$productId/stores/$storeId/price';

  /// "Pranešti apie klaidą" for one price entry.
  static String reportPrice(int priceEntryId) => '/prices/$priceEntryId/report';
  /// "Pridėti produktą" with the first price in one store.
  static String addProduct(int storeId) => '/stores/$storeId/add-product';

  /// Price history of one product in one store; opened from the comparison.
  static String priceHistory(int productId, int storeId) =>
      '/products/$productId/stores/$storeId/history';
  static const search = '/search';
  static const account = '/account';
  static const settings = '/account/settings';
  static const login = '/account/login';
  static const register = '/account/register';
  static const forgotPassword = '/account/forgot-password';
  static const resetPassword = '/account/reset-password';

  /// "Administravimas" and its two sections; shown to administrators only.
  static const admin = '/account/admin';
  static const adminCatalog = '/account/admin/catalog';

  /// [kind] is "stores" or "products".
  static String adminList(String kind) => '$adminCatalog/$kind';
  static String adminNewItem(String kind) => '$adminCatalog/$kind/new';
  static String adminItem(String kind, int id) => '$adminCatalog/$kind/$id';
  static String adminMerge(String kind, int id) => '$adminCatalog/$kind/$id/merge';
  static const adminReports = '/account/admin/reports';
  static String adminReport(int reportId) => '/account/admin/reports/$reportId';
}
