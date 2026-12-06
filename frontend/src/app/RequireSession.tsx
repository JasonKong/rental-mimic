import { Spin } from 'antd';
import { Navigate, Outlet, useLocation } from 'react-router';
import { useGetMe } from '../api/endpoints/auth/auth';
import { ErrorResult } from './ErrorPages';
import { SessionContext } from './session';

/** Renders its routes for a signed-in user; anyone else goes to sign in, then comes back. */
export function RequireSession() {
  const location = useLocation();
  const me = useGetMe({ query: { meta: { sessionCheck: true }, staleTime: Infinity } });

  if (me.isPending) {
    return <Spin fullscreen description="Loading" />;
  }

  if (me.isError) {
    return me.error.status === 401 ? (
      <Navigate to="/sign-in" replace state={{ from: location }} />
    ) : (
      <ErrorResult error={me.error} />
    );
  }

  return (
    <SessionContext value={me.data}>
      <Outlet />
    </SessionContext>
  );
}
