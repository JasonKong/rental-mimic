import type { RouteObject } from 'react-router';
import { AssetListPage } from '../features/assets/AssetListPage';
import { AssetPage } from '../features/assets/AssetPage';
import { NewAssetPage } from '../features/assets/NewAssetPage';
import { BranchBoardPage } from '../features/board/BranchBoardPage';
import { AvailabilityCalendarPage } from '../features/availability/AvailabilityCalendarPage';
import { AvailabilitySearchPage } from '../features/availability/AvailabilitySearchPage';
import { TimelinePage } from '../features/availability/TimelinePage';
import { BranchListPage } from '../features/branches/BranchListPage';
import { BranchPage } from '../features/branches/BranchPage';
import { CatalogueBrowserPage } from '../features/catalogue/CatalogueBrowserPage';
import { CategoriesPage } from '../features/catalogue/CategoriesPage';
import { NewProductPage } from '../features/catalogue/NewProductPage';
import { ProductPage } from '../features/catalogue/ProductPage';
import { NewBranchPage } from '../features/branches/NewBranchPage';
import { CustomerListPage } from '../features/customers/CustomerListPage';
import { CustomerPage } from '../features/customers/CustomerPage';
import { NewCustomerPage } from '../features/customers/NewCustomerPage';
import { EditOrderPage } from '../features/orders/EditOrderPage';
import { NewOrderPage } from '../features/orders/NewOrderPage';
import { OrderListPage } from '../features/orders/OrderListPage';
import { OrderPage } from '../features/orders/OrderPage';
import { PriceListPage } from '../features/pricing/PriceListPage';
import { PriceListsPage } from '../features/pricing/PriceListsPage';
import { QuotePage } from '../features/quotes/QuotePage';
import { RegionListPage } from '../features/regions/RegionListPage';
import { AppShell } from './AppShell';
import { ForbiddenPage, NotFoundPage } from './ErrorPages';
import { HomePage } from './HomePage';
import { RequireSession } from './RequireSession';
import { RootLayout } from './RootLayout';
import { SignInPage } from './SignInPage';

export const routes: RouteObject[] = [
  {
    element: <RootLayout />,
    children: [
      { path: 'sign-in', element: <SignInPage /> },
      {
        element: <RequireSession />,
        children: [
          {
            element: <AppShell />,
            children: [
              { index: true, element: <HomePage /> },
              { path: 'orders', element: <OrderListPage /> },
              { path: 'orders/new', element: <NewOrderPage /> },
              { path: 'orders/:id', element: <OrderPage /> },
              { path: 'orders/:id/edit', element: <EditOrderPage /> },
              { path: 'orders/:id/check-out', element: <OrderPage dialog="CheckOut" /> },
              { path: 'orders/:id/check-in', element: <OrderPage dialog="CheckIn" /> },
              { path: 'board', element: <BranchBoardPage /> },
              { path: 'branches', element: <BranchListPage /> },
              { path: 'branches/new', element: <NewBranchPage /> },
              { path: 'branches/:id', element: <BranchPage /> },
              { path: 'regions', element: <RegionListPage /> },
              { path: 'catalogue', element: <CatalogueBrowserPage /> },
              { path: 'catalogue/categories', element: <CategoriesPage /> },
              { path: 'catalogue/products/new', element: <NewProductPage /> },
              { path: 'catalogue/products/:id', element: <ProductPage /> },
              { path: 'assets', element: <AssetListPage /> },
              { path: 'assets/new', element: <NewAssetPage /> },
              { path: 'assets/:id', element: <AssetPage /> },
              { path: 'availability', element: <AvailabilitySearchPage /> },
              { path: 'availability/calendar', element: <AvailabilityCalendarPage /> },
              { path: 'availability/timeline', element: <TimelinePage /> },
              { path: 'customers', element: <CustomerListPage /> },
              { path: 'customers/new', element: <NewCustomerPage /> },
              { path: 'customers/:id', element: <CustomerPage /> },
              { path: 'price-lists', element: <PriceListsPage /> },
              { path: 'price-lists/:id', element: <PriceListPage /> },
              { path: 'quote', element: <QuotePage /> },
              { path: 'forbidden', element: <ForbiddenPage /> },
              { path: '*', element: <NotFoundPage /> },
            ],
          },
        ],
      },
    ],
  },
];
