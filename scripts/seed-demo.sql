-- ============================================================
-- Script de população do banco demo para testes PITR
-- Executar: docker exec -i dunckops-postgres-demo psql -U postgres -d demo < scripts/seed-demo.sql
-- ============================================================

SET statement_timeout = 0;
SET lock_timeout = 0;
SET client_encoding = 'UTF8';
SET standard_conforming_strings = on;
SET check_function_bodies = false;
SET client_min_messages = warning;

-- ============================================================
-- 1. SCHEMA
-- ============================================================

CREATE TABLE IF NOT EXISTS users (
    id          SERIAL PRIMARY KEY,
    name        VARCHAR(100) NOT NULL,
    email       VARCHAR(150) UNIQUE NOT NULL,
    role        VARCHAR(20) DEFAULT 'customer',
    balance     DECIMAL(12,2) DEFAULT 0.00,
    created_at  TIMESTAMPTZ DEFAULT NOW(),
    updated_at  TIMESTAMPTZ DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS products (
    id          SERIAL PRIMARY KEY,
    name        VARCHAR(200) NOT NULL,
    category    VARCHAR(50) NOT NULL,
    price       DECIMAL(10,2) NOT NULL,
    stock       INTEGER DEFAULT 0,
    created_at  TIMESTAMPTZ DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS orders (
    id          SERIAL PRIMARY KEY,
    user_id     INTEGER REFERENCES users(id),
    total       DECIMAL(12,2) NOT NULL,
    status      VARCHAR(20) DEFAULT 'pending',
    created_at  TIMESTAMPTZ DEFAULT NOW(),
    updated_at  TIMESTAMPTZ DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS order_items (
    id          SERIAL PRIMARY KEY,
    order_id    INTEGER REFERENCES orders(id),
    product_id  INTEGER REFERENCES products(id),
    quantity    INTEGER NOT NULL DEFAULT 1,
    unit_price  DECIMAL(10,2) NOT NULL
);

CREATE TABLE IF NOT EXISTS transactions (
    id          SERIAL PRIMARY KEY,
    order_id    INTEGER REFERENCES orders(id),
    type        VARCHAR(10) NOT NULL, -- 'credit', 'debit'
    amount      DECIMAL(12,2) NOT NULL,
    description VARCHAR(200),
    created_at  TIMESTAMPTZ DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_orders_user_id ON orders(user_id);
CREATE INDEX IF NOT EXISTS idx_orders_status ON orders(status);
CREATE INDEX IF NOT EXISTS idx_order_items_order_id ON order_items(order_id);
CREATE INDEX IF NOT EXISTS idx_transactions_order_id ON transactions(order_id);

-- ============================================================
-- 2. SEED: Usuários (50)
-- ============================================================

INSERT INTO users (name, email, role, balance)
SELECT
    'User ' || g,
    'user' || g || '@demo.pitr',
    CASE WHEN g <= 5 THEN 'admin' WHEN g <= 15 THEN 'vip' ELSE 'customer' END,
    (random() * 5000)::DECIMAL(12,2)
FROM generate_series(1, 50) AS g;

-- ============================================================
-- 3. SEED: Produtos (100)
-- ============================================================

INSERT INTO products (name, category, price, stock)
SELECT
    'Product ' || g || ' - ' || (ARRAY['Electronics','Books','Clothing','Food','Tools','Sports','Home','Garden','Auto','Health'])[1 + (g % 10)],
    (ARRAY['Electronics','Books','Clothing','Food','Tools','Sports','Home','Garden','Auto','Health'])[1 + (g % 10)],
    (10 + random() * 990)::DECIMAL(10,2),
    (random() * 500)::INTEGER
FROM generate_series(1, 100) AS g;

-- ============================================================
-- 4. SEED: Pedidos (200) + Itens + Transações
-- ============================================================

DO $$
DECLARE
    v_order_id INTEGER;
    v_user_id INTEGER;
    v_total DECIMAL(12,2);
    v_item_count INTEGER;
    v_product_id INTEGER;
    v_qty INTEGER;
    v_price DECIMAL(10,2);
    v_status VARCHAR(20);
    v_past_date TIMESTAMPTZ;
BEGIN
    FOR i IN 1..200 LOOP
        v_user_id := 1 + (random() * 49)::INTEGER;
        v_item_count := 1 + (random() * 4)::INTEGER;
        v_total := 0;
        v_past_date := NOW() - (random() * 30 || ' days')::INTERVAL;

        INSERT INTO orders (user_id, total, status, created_at, updated_at)
        VALUES (v_user_id, 0, 'pending', v_past_date, v_past_date)
        RETURNING id INTO v_order_id;

        FOR j IN 1..v_item_count LOOP
            v_product_id := 1 + (random() * 99)::INTEGER;
            v_qty := 1 + (random() * 5)::INTEGER;
            SELECT price INTO v_price FROM products WHERE id = v_product_id;

            INSERT INTO order_items (order_id, product_id, quantity, unit_price)
            VALUES (v_order_id, v_product_id, v_qty, v_price);

            v_total := v_total + (v_price * v_qty);
        END LOOP;

        v_status := (ARRAY['pending','processing','shipped','completed','cancelled'])[1 + (random() * 4)::INTEGER];

        UPDATE orders SET total = v_total, status = v_status, updated_at = NOW() WHERE id = v_order_id;

        INSERT INTO transactions (order_id, type, amount, description, created_at)
        VALUES (v_order_id, 'debit', v_total, 'Order #' || v_order_id || ' - ' || v_status, v_past_date);
    END LOOP;
END $$;

-- ============================================================
-- 5. UPDATES para gerar WAL activity (simula atividade contínua)
-- ============================================================

-- Atualiza saldos de usuários
UPDATE users SET balance = balance + (random() * 200 - 50)::DECIMAL(12,2), updated_at = NOW()
WHERE id <= 20;

-- Atualiza estoque de produtos
UPDATE products SET stock = GREATEST(0, stock - (random() * 20)::INTEGER)
WHERE id <= 30;

-- Muda status de pedidos pendentes
UPDATE orders SET status = 'processing', updated_at = NOW()
WHERE status = 'pending' AND id <= 50;

-- ============================================================
-- 6. FORÇA WAL SWITCH (para gerar WAL segments)
-- ============================================================

SELECT pg_switch_wal();

-- ============================================================
-- 7. MAIS ATIVIDADE (para ter WAL suficiente para PITR)
-- ============================================================

-- Insert de novos usuários
INSERT INTO users (name, email, role, balance)
SELECT
    'NewUser ' || g,
    'new' || g || '@demo.pitr',
    'customer',
    (random() * 1000)::DECIMAL(12,2)
FROM generate_series(1, 20) AS g;

-- Insert de novos produtos
INSERT INTO products (name, category, price, stock)
SELECT
    'NewProduct ' || g || ' - ' || (ARRAY['Electronics','Books','Clothing','Food','Tools'])[1 + (g % 5)],
    (ARRAY['Electronics','Books','Clothing','Food','Tools'])[1 + (g % 5)],
    (5 + random() * 500)::DECIMAL(10,2),
    (random() * 300)::INTEGER
FROM generate_series(1, 30) AS g;

-- Mais pedidos
DO $$
DECLARE
    v_order_id INTEGER;
    v_user_id INTEGER;
    v_total DECIMAL(12,2);
    v_product_id INTEGER;
    v_qty INTEGER;
    v_price DECIMAL(10,2);
BEGIN
    FOR i IN 1..50 LOOP
        v_user_id := 1 + (random() * 69)::INTEGER;
        v_total := 0;

        INSERT INTO orders (user_id, total, status)
        VALUES (v_user_id, 0, 'pending')
        RETURNING id INTO v_order_id;

        FOR j IN 1..3 LOOP
            v_product_id := 1 + (random() * 129)::INTEGER;
            v_qty := 1 + (random() * 3)::INTEGER;
            SELECT price INTO v_price FROM products WHERE id = v_product_id;

            INSERT INTO order_items (order_id, product_id, quantity, unit_price)
            VALUES (v_order_id, v_product_id, v_qty, v_price);

            v_total := v_total + (v_price * v_qty);
        END LOOP;

        UPDATE orders SET total = v_total, status = 'completed', updated_at = NOW() WHERE id = v_order_id;

        INSERT INTO transactions (order_id, type, amount, description)
        VALUES (v_order_id, 'debit', v_total, 'Order #' || v_order_id);
    END LOOP;
END $$;

-- ============================================================
-- 8. DELETES (para ter dados removidos - útil para testar PITR)
-- ============================================================

DELETE FROM order_items WHERE order_id > 200;
DELETE FROM orders WHERE id > 200;
DELETE FROM transactions WHERE order_id > 200;

-- ============================================================
-- 9. SWITCH WAL FINAL + CHECKPOINT
-- ============================================================

SELECT pg_switch_wal();
CHECKPOINT;

-- ============================================================
-- 10. RESUMO
-- ============================================================

SELECT '=== RESUMO DO BANCO DEMO ===' AS info;
SELECT 'Users: ' || COUNT(*) FROM users;
SELECT 'Products: ' || COUNT(*) FROM products;
SELECT 'Orders: ' || COUNT(*) FROM orders;
SELECT 'Order Items: ' || COUNT(*) FROM order_items;
SELECT 'Transactions: ' || COUNT(*) FROM transactions;
SELECT 'WAL LSN: ' || pg_current_wal_lsn()::TEXT;
SELECT 'Database Size: ' || pg_size_pretty(pg_database_size('demo'));
