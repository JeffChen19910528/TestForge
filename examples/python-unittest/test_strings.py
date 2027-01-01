import unittest

from strings import slug


class SlugTests(unittest.TestCase):
    def test_joins_words(self):
        self.assertEqual(slug("Hello World"), "hello-world")

    def test_empty(self):
        self.assertEqual(slug(""), "")

    def test_intentionally_failing_example(self):
        self.assertEqual(slug("A B"), "a_b")

    @unittest.skip("Demonstrates a skipped test")
    def test_skipped_example(self):
        pass


if __name__ == "__main__":
    unittest.main()
