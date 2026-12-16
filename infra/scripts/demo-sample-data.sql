CREATE TABLE IF NOT EXISTS customers (
    id BIGSERIAL PRIMARY KEY,
    name TEXT NOT NULL,
    email TEXT NOT NULL UNIQUE,
    plan TEXT NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS orders (
    id BIGSERIAL PRIMARY KEY,
    customer_id BIGINT NOT NULL REFERENCES customers(id),
    status TEXT NOT NULL,
    total_cents INTEGER NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS payments (
    id BIGSERIAL PRIMARY KEY,
    order_id BIGINT NOT NULL REFERENCES orders(id),
    provider TEXT NOT NULL,
    status TEXT NOT NULL,
    amount_cents INTEGER NOT NULL,
    processed_at TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE TABLE IF NOT EXISTS integration_events (
    id BIGSERIAL PRIMARY KEY,
    event_type TEXT NOT NULL,
    status TEXT NOT NULL,
    payload_size_bytes INTEGER NOT NULL,
    occurred_at TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE INDEX IF NOT EXISTS ix_orders_customer_created_at ON orders (customer_id, created_at DESC);
CREATE INDEX IF NOT EXISTS ix_payments_order_id ON payments (order_id);
CREATE INDEX IF NOT EXISTS ix_integration_events_occurred_at ON integration_events (occurred_at DESC);

INSERT INTO customers (name, email, plan, created_at)
SELECT
    'Cliente ' || item,
    'cliente' || item || '@example.test',
    CASE item % 3 WHEN 0 THEN 'Enterprise' WHEN 1 THEN 'Growth' ELSE 'Pro' END,
    now() - (item || ' days')::interval
FROM generate_series(1, 24) AS item
ON CONFLICT (email) DO NOTHING;

INSERT INTO orders (customer_id, status, total_cents, created_at)
SELECT
    customer.id,
    CASE customer.id % 4 WHEN 0 THEN 'paid' WHEN 1 THEN 'pending' WHEN 2 THEN 'fulfilled' ELSE 'refunded' END,
    4900 + (customer.id * 275),
    now() - (customer.id || ' hours')::interval
FROM customers AS customer
WHERE NOT EXISTS (SELECT 1 FROM orders);

INSERT INTO payments (order_id, provider, status, amount_cents, processed_at)
SELECT
    orders.id,
    CASE orders.id % 2 WHEN 0 THEN 'stripe' ELSE 'pix' END,
    CASE WHEN orders.status IN ('paid', 'fulfilled') THEN 'confirmed' ELSE 'pending' END,
    orders.total_cents,
    orders.created_at + interval '2 minutes'
FROM orders
WHERE NOT EXISTS (SELECT 1 FROM payments);

INSERT INTO integration_events (event_type, status, payload_size_bytes, occurred_at)
SELECT
    CASE item % 3 WHEN 0 THEN 'invoice.issued' WHEN 1 THEN 'order.updated' ELSE 'customer.synced' END,
    CASE WHEN item % 7 = 0 THEN 'retrying' ELSE 'processed' END,
    1024 + item * 73,
    now() - (item || ' minutes')::interval
FROM generate_series(1, 40) AS item
WHERE NOT EXISTS (SELECT 1 FROM integration_events);
