import { Button, Card, Result, Skeleton, Typography } from 'antd';
import { Link, useParams } from 'react-router';
import { useGetOrder } from '../../api/endpoints/orders/orders';
import { ErrorResult, NotFoundPage } from '../../app/ErrorPages';
import { readId } from '../../app/listParams';
import { orderStatusLabels } from './orderStatus';
import { OrderForm } from './OrderForm';

/** Edits a quote or a reserved order in the order form; any other order cannot change. */
export function EditOrderPage() {
  const id = readId(useParams().id ?? null);
  if (id === undefined) {
    return <NotFoundPage />;
  }

  return <EditOrder key={id} id={id} />;
}

function EditOrder({ id }: { id: number }) {
  const order = useGetOrder(id, { query: { meta: { handlesErrors: true } } });

  if (order.isPending) {
    return <Skeleton active />;
  }

  if (order.isError) {
    return <ErrorResult error={order.error} />;
  }

  const data = order.data;
  const back = <Link to={`/orders/${data.id}`}>Order {data.number}</Link>;
  if (!data.allowedActions.includes('Edit')) {
    return (
      <Result
        status="info"
        title={`Order ${data.number} cannot be edited.`}
        subTitle={`It is ${orderStatusLabels[data.status].toLowerCase()}: only quotes and reserved orders change.`}
        extra={
          <Link to={`/orders/${data.id}`}>
            <Button type="primary">Back to the order</Button>
          </Link>
        }
      />
    );
  }

  return (
    <Card>
      {back}
      <Typography.Title level={3}>Edit order {data.number}</Typography.Title>
      <OrderForm key={data.version} order={data} />
    </Card>
  );
}
