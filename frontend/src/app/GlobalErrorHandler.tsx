import { useQueryClient } from '@tanstack/react-query';
import { App } from 'antd';
import { useEffect, useRef } from 'react';
import { useLocation, useNavigate } from 'react-router';
import { isSessionEnded, subscribeToErrors } from './errorBus';
import { describeError } from './errors';

/**
 * The app's one error handler. An ended session sends the user to sign in and remembers where
 * they were; every other error becomes a notification.
 */
export function GlobalErrorHandler() {
  const { notification } = App.useApp();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const location = useLocation();
  const locationRef = useRef(location);

  useEffect(() => {
    locationRef.current = location;
  }, [location]);

  useEffect(
    () =>
      subscribeToErrors((error) => {
        if (isSessionEnded(error)) {
          queryClient.clear();
          void navigate('/sign-in', { replace: true, state: { from: locationRef.current } });
          return;
        }

        const { title, detail } = describeError(error);
        notification.error({ title, description: detail, key: title });
      }),
    [navigate, notification, queryClient],
  );

  return null;
}
