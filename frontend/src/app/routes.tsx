import type { RouteObject } from 'react-router';
import { BranchListPage } from '../features/branches/BranchListPage';
import { BranchPage } from '../features/branches/BranchPage';
import { NewBranchPage } from '../features/branches/NewBranchPage';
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
              { path: 'branches', element: <BranchListPage /> },
              { path: 'branches/new', element: <NewBranchPage /> },
              { path: 'branches/:id', element: <BranchPage /> },
              { path: 'regions', element: <RegionListPage /> },
              { path: 'forbidden', element: <ForbiddenPage /> },
              { path: '*', element: <NotFoundPage /> },
            ],
          },
        ],
      },
    ],
  },
];
