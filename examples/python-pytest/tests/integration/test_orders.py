import sqlite3

from shop import save_order


def test_order_is_persisted(tmp_path):
    connection = sqlite3.connect(tmp_path / "orders.db")
    try:
        order = save_order(connection, 12.5)
        assert connection.execute("select amount from orders where id = ?", (order,)).fetchone() == (12.5,)
    finally:
        connection.close()
