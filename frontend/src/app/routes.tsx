import type { RouteObject } from 'react-router';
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
              { path: 'forbidden', element: <ForbiddenPage /> },
              { path: '*', element: <NotFoundPage /> },
            ],
          },
        ],
      },
    ],
  },
];
