import type { UseQueryResult } from '@tanstack/react-query';
import { Alert, Empty, Spin } from 'antd';
import type { QuoteResponse } from '../../api/model';
import { describeError } from '../../app/errors';
import { ApiError } from '../../app/http';
import { QuoteBreakdown } from './QuoteBreakdown';
import { describeField } from './quoteFormat';

/**
 * A live quote: why there is none yet, the API's reason it cannot be priced, or its working, which
 * stays on screen while a new price is fetched.
 */
export function QuoteResult({
  quote,
  ready,
  why,
  timeZone,
}: {
  quote: UseQueryResult<QuoteResponse>;
  ready: boolean;
  why: string;
  timeZone?: string;
}) {
  if (!ready) {
    return <Empty description={why} />;
  }

  if (quote.isError) {
    const error = quote.error;
    if (error instanceof ApiError && error.code === 'NO_PRICE') {
      return (
        <Alert
          type="warning"
          showIcon
          title={error.problem.title ?? 'There is no price for this quote.'}
          description={error.problem.detail}
        />
      );
    }

    if (error instanceof ApiError && error.code === 'VALIDATION_FAILED') {
      return (
        <Alert
          type="error"
          showIcon
          title="This quote cannot be priced."
          description={
            <ul style={{ margin: 0, paddingLeft: 20 }}>
              {Object.entries(error.fieldErrors).flatMap(([key, messages]) =>
                messages.map((message) => (
                  <li key={`${key}:${message}`}>
                    {describeField(key)}: {message}
                  </li>
                )),
              )}
            </ul>
          }
        />
      );
    }

    const { title, detail } = describeError(error);
    return <Alert type="error" showIcon title={title} description={detail} />;
  }

  if (quote.data === undefined) {
    return <Spin />;
  }

  return (
    <Spin spinning={quote.isFetching}>
      <QuoteBreakdown quote={quote.data} timeZone={timeZone} />
    </Spin>
  );
}
