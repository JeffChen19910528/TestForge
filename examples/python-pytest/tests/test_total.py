import pytest

from shop import total


def test_total():
    print("computing total")
    assert total([1.5, 2.5]) == 4.0


@pytest.mark.parametrize("discount,expected", [(0.0, 10.0), (0.5, 5.0)])
def test_discount(discount, expected):
    assert total([10], discount) == expected


def test_rejects_bad_discount():
    with pytest.raises(ValueError):
        total([1], 2)


def test_intentionally_failing_example():
    assert total([1, 1]) == 3


@pytest.mark.skip(reason="Demonstrates a skipped test")
def test_skipped_example():
    pass
