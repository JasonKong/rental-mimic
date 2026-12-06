import { Outlet } from 'react-router';
import { GlobalErrorHandler } from './GlobalErrorHandler';

export function RootLayout() {
  return (
    <>
      <GlobalErrorHandler />
      <Outlet />
    </>
  );
}
