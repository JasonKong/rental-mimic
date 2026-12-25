import { Spin } from 'antd';
import { Navigate, type RouteObject } from 'react-router';
import { AppShell } from './AppShell';
import { ForbiddenPage, NotFoundPage } from './ErrorPages';
import { HomePage } from './HomePage';
import { RequireSession } from './RequireSession';
import { RootLayout } from './RootLayout';
import { SignInPage } from './SignInPage';

export const routes: RouteObject[] = [
  {
    element: <RootLayout />,
    // Each page's code loads the first time its route is visited (lazy); this shows meanwhile on
    // the first load. Later, the current page stays until the next one has loaded.
    hydrateFallbackElement: <Spin fullscreen description="Loading" />,
    children: [
      { path: 'sign-in', element: <SignInPage /> },
      {
        element: <RequireSession />,
        children: [
          {
            element: <AppShell />,
            children: [
              { index: true, element: <HomePage /> },
              {
                path: 'orders',
                lazy: () =>
                  import('../features/orders/OrderListPage').then((m) => ({
                    Component: m.OrderListPage,
                  })),
              },
              {
                path: 'orders/new',
                lazy: () =>
                  import('../features/orders/NewOrderPage').then((m) => ({
                    Component: m.NewOrderPage,
                  })),
              },
              {
                path: 'orders/:id',
                lazy: () =>
                  import('../features/orders/OrderPage').then((m) => ({ Component: m.OrderPage })),
              },
              {
                path: 'orders/:id/invoice',
                lazy: () =>
                  import('../features/orders/InvoicePage').then((m) => ({
                    Component: m.InvoicePage,
                  })),
              },
              {
                path: 'orders/:id/credit-notes/:creditNoteId',
                lazy: () =>
                  import('../features/orders/CreditNotePage').then((m) => ({
                    Component: m.CreditNotePage,
                  })),
              },
              {
                path: 'orders/:id/debit-notes/:debitNoteId',
                lazy: () =>
                  import('../features/orders/DebitNotePage').then((m) => ({
                    Component: m.DebitNotePage,
                  })),
              },
              {
                path: 'orders/:id/edit',
                lazy: () =>
                  import('../features/orders/EditOrderPage').then((m) => ({
                    Component: m.EditOrderPage,
                  })),
              },
              {
                path: 'orders/:id/check-out',
                lazy: () =>
                  import('../features/orders/OrderPage').then((m) => ({
                    element: <m.OrderPage dialog="CheckOut" />,
                  })),
              },
              {
                path: 'orders/:id/check-in',
                lazy: () =>
                  import('../features/orders/OrderPage').then((m) => ({
                    element: <m.OrderPage dialog="CheckIn" />,
                  })),
              },
              {
                path: 'transfers',
                lazy: () =>
                  import('../features/transfers/TransferListPage').then((m) => ({
                    Component: m.TransferListPage,
                  })),
              },
              {
                path: 'transfers/new',
                lazy: () =>
                  import('../features/transfers/NewTransferPage').then((m) => ({
                    Component: m.NewTransferPage,
                  })),
              },
              {
                path: 'transfers/:id',
                lazy: () =>
                  import('../features/transfers/TransferPage').then((m) => ({
                    Component: m.TransferPage,
                  })),
              },
              { path: 'reports', element: <Navigate to="/reports/utilisation" replace /> },
              {
                path: 'reports/utilisation',
                lazy: () =>
                  import('../features/reports/UtilisationPage').then((m) => ({
                    Component: m.UtilisationPage,
                  })),
              },
              {
                path: 'reports/revenue',
                lazy: () =>
                  import('../features/reports/RevenuePage').then((m) => ({
                    Component: m.RevenuePage,
                  })),
              },
              {
                path: 'reports/receivables',
                lazy: () =>
                  import('../features/reports/ReceivablesPage').then((m) => ({
                    Component: m.ReceivablesPage,
                  })),
              },
              {
                path: 'reports/repairs',
                lazy: () =>
                  import('../features/reports/RepairsPage').then((m) => ({
                    Component: m.RepairsPage,
                  })),
              },
              {
                path: 'board',
                lazy: () =>
                  import('../features/board/BranchBoardPage').then((m) => ({
                    Component: m.BranchBoardPage,
                  })),
              },
              {
                path: 'branches',
                lazy: () =>
                  import('../features/branches/BranchListPage').then((m) => ({
                    Component: m.BranchListPage,
                  })),
              },
              {
                path: 'branches/new',
                lazy: () =>
                  import('../features/branches/NewBranchPage').then((m) => ({
                    Component: m.NewBranchPage,
                  })),
              },
              {
                path: 'branches/:id',
                lazy: () =>
                  import('../features/branches/BranchPage').then((m) => ({
                    Component: m.BranchPage,
                  })),
              },
              {
                path: 'regions',
                lazy: () =>
                  import('../features/regions/RegionListPage').then((m) => ({
                    Component: m.RegionListPage,
                  })),
              },
              {
                path: 'catalogue',
                lazy: () =>
                  import('../features/catalogue/CatalogueBrowserPage').then((m) => ({
                    Component: m.CatalogueBrowserPage,
                  })),
              },
              {
                path: 'catalogue/categories',
                lazy: () =>
                  import('../features/catalogue/CategoriesPage').then((m) => ({
                    Component: m.CategoriesPage,
                  })),
              },
              {
                path: 'catalogue/products/new',
                lazy: () =>
                  import('../features/catalogue/NewProductPage').then((m) => ({
                    Component: m.NewProductPage,
                  })),
              },
              {
                path: 'catalogue/products/:id',
                lazy: () =>
                  import('../features/catalogue/ProductPage').then((m) => ({
                    Component: m.ProductPage,
                  })),
              },
              {
                path: 'assets',
                lazy: () =>
                  import('../features/assets/AssetListPage').then((m) => ({
                    Component: m.AssetListPage,
                  })),
              },
              {
                path: 'assets/new',
                lazy: () =>
                  import('../features/assets/NewAssetPage').then((m) => ({
                    Component: m.NewAssetPage,
                  })),
              },
              {
                path: 'assets/:id',
                lazy: () =>
                  import('../features/assets/AssetPage').then((m) => ({ Component: m.AssetPage })),
              },
              {
                path: 'availability',
                lazy: () =>
                  import('../features/availability/AvailabilitySearchPage').then((m) => ({
                    Component: m.AvailabilitySearchPage,
                  })),
              },
              {
                path: 'availability/calendar',
                lazy: () =>
                  import('../features/availability/AvailabilityCalendarPage').then((m) => ({
                    Component: m.AvailabilityCalendarPage,
                  })),
              },
              {
                path: 'availability/timeline',
                lazy: () =>
                  import('../features/availability/TimelinePage').then((m) => ({
                    Component: m.TimelinePage,
                  })),
              },
              {
                path: 'customers',
                lazy: () =>
                  import('../features/customers/CustomerListPage').then((m) => ({
                    Component: m.CustomerListPage,
                  })),
              },
              {
                path: 'customers/new',
                lazy: () =>
                  import('../features/customers/NewCustomerPage').then((m) => ({
                    Component: m.NewCustomerPage,
                  })),
              },
              {
                path: 'customers/:id',
                lazy: () =>
                  import('../features/customers/CustomerPage').then((m) => ({
                    Component: m.CustomerPage,
                  })),
              },
              {
                path: 'price-lists',
                lazy: () =>
                  import('../features/pricing/PriceListsPage').then((m) => ({
                    Component: m.PriceListsPage,
                  })),
              },
              {
                path: 'price-lists/:id',
                lazy: () =>
                  import('../features/pricing/PriceListPage').then((m) => ({
                    Component: m.PriceListPage,
                  })),
              },
              {
                path: 'quote',
                lazy: () =>
                  import('../features/quotes/QuotePage').then((m) => ({ Component: m.QuotePage })),
              },
              {
                path: 'users',
                lazy: () =>
                  import('../features/users/UserListPage').then((m) => ({
                    Component: m.UserListPage,
                  })),
              },
              {
                path: 'users/:id',
                lazy: () =>
                  import('../features/users/UserPage').then((m) => ({ Component: m.UserPage })),
              },
              {
                path: 'audit',
                lazy: () =>
                  import('../features/audit/AuditLogPage').then((m) => ({
                    Component: m.AuditLogPage,
                  })),
              },
              {
                path: 'account',
                lazy: () =>
                  import('../features/account/AccountPage').then((m) => ({
                    Component: m.AccountPage,
                  })),
              },
              { path: 'forbidden', element: <ForbiddenPage /> },
              { path: '*', element: <NotFoundPage /> },
            ],
          },
        ],
      },
    ],
  },
];
