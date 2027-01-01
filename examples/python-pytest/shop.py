import sqlite3


def total(prices, discount=0.0):
    if not 0 <= discount < 1:
        raise ValueError("discount out of range")
    return round(sum(prices) * (1 - discount), 2)


def save_order(connection: sqlite3.Connection, amount: float) -> int:
    connection.execute("create table if not exists orders(id integer primary key, amount real)")
    cursor = connection.execute("insert into orders(amount) values (?)", (amount,))
    return cursor.lastrowid
