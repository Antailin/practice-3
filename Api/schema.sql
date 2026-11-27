CREATE TABLE IF NOT EXISTS users (
 id INTEGER PRIMARY KEY, login TEXT NOT NULL, login_key TEXT NOT NULL UNIQUE, password_hash TEXT NOT NULL,
 phone TEXT NOT NULL, address TEXT NOT NULL, role TEXT NOT NULL CHECK (role IN ('Customer','Manager'))
);
CREATE TABLE IF NOT EXISTS clothing_types (id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE);
CREATE TABLE IF NOT EXISTS products (
 id INTEGER PRIMARY KEY, name TEXT NOT NULL, search_name TEXT NOT NULL, price_cents INTEGER NOT NULL CHECK(price_cents > 0),
 description TEXT NOT NULL, purchase_count INTEGER NOT NULL DEFAULT 0 CHECK(purchase_count >= 0),
 type_id INTEGER NOT NULL REFERENCES clothing_types(id), available INTEGER NOT NULL CHECK(available IN (0,1))
);
CREATE TABLE IF NOT EXISTS sizes (id INTEGER PRIMARY KEY, label TEXT NOT NULL UNIQUE, number INTEGER NOT NULL UNIQUE);
CREATE TABLE IF NOT EXISTS stock (
 product_id INTEGER NOT NULL REFERENCES products(id), size_id INTEGER NOT NULL REFERENCES sizes(id),
 quantity INTEGER NOT NULL CHECK(quantity >= 0), PRIMARY KEY(product_id,size_id)
);
CREATE TABLE IF NOT EXISTS orders (
 id INTEGER PRIMARY KEY, created_at TEXT NOT NULL, status TEXT NOT NULL
 CHECK(status IN ('Placed','Processing','Shipped','Completed','Cancelled')), user_id INTEGER NOT NULL REFERENCES users(id)
);
CREATE TABLE IF NOT EXISTS order_items (
 order_id INTEGER NOT NULL REFERENCES orders(id), product_id INTEGER NOT NULL, size_id INTEGER NOT NULL,
 quantity INTEGER NOT NULL CHECK(quantity > 0), unit_price_cents INTEGER NOT NULL CHECK(unit_price_cents > 0),
 PRIMARY KEY(order_id,product_id,size_id), FOREIGN KEY(product_id,size_id) REFERENCES stock(product_id,size_id)
);
CREATE INDEX IF NOT EXISTS orders_status ON orders(status);
CREATE INDEX IF NOT EXISTS orders_user ON orders(user_id);
INSERT OR IGNORE INTO clothing_types VALUES (1,'Футболка'),(2,'Худи');
INSERT OR IGNORE INTO sizes VALUES (1,'S',44),(2,'M',46),(3,'L',48),(4,'XL',50);
INSERT OR IGNORE INTO products VALUES
 (1,'Футболка Классика','ФУТБОЛКА КЛАССИКА',129000,'Хлопковая футболка прямого кроя.',0,1,1),
 (2,'Футболка Графика','ФУТБОЛКА ГРАФИКА',159000,'Футболка с контрастным принтом.',0,1,1),
 (3,'Худи Север','ХУДИ СЕВЕР',279000,'Худи с карманом и капюшоном.',0,2,1);
INSERT OR IGNORE INTO stock VALUES
 (1,1,8),(1,2,14),(1,3,10),(1,4,5),(2,1,4),(2,2,9),(2,3,6),(3,2,6),(3,3,8),(3,4,4);
