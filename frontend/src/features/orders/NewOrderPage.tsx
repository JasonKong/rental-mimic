import { Card, Typography } from 'antd';
import { Link } from 'react-router';
import { OrderForm } from './OrderForm';

/** A new order, written in steps and saved as a quote or confirmed. */
export function NewOrderPage() {
  return (
    <Card>
      <Link to="/orders">All orders</Link>
      <Typography.Title level={3}>New order</Typography.Title>
      <OrderForm />
    </Card>
  );
}
