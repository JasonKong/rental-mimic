import { Button, Result } from 'antd';
import { Link } from 'react-router';
import { describeError } from './errors';
import { ApiError } from './http';

const home = (
  <Link to="/">
    <Button type="primary">Back to the start</Button>
  </Link>
);

export function NotFoundPage() {
  return (
    <Result
      status="404"
      title="Not found"
      subTitle="There is nothing at this address."
      extra={home}
    />
  );
}

export function ForbiddenPage() {
  return (
    <Result
      status="403"
      title="Not allowed"
      subTitle="Your role does not allow this. Ask an admin if you need it."
      extra={home}
    />
  );
}

/** What a page shows when the data it is about could not be loaded. */
export function ErrorResult({ error }: { error: unknown }) {
  if (error instanceof ApiError && error.status === 404) {
    return <NotFoundPage />;
  }

  if (error instanceof ApiError && error.status === 403) {
    return <ForbiddenPage />;
  }

  const { title, detail } = describeError(error);
  return <Result status="error" title={title} subTitle={detail} extra={home} />;
}
