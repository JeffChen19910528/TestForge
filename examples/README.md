# Example projects

Real projects used to verify each adapter. Several contain **one intentionally failing and one skipped test**
so that failure reporting can be seen; those are not defects in TestForge.

- `mock-service`: a service whose dependencies and database are simulated by TestForge (8 tests).
- `mq-orders`: message tests; needs RabbitMQ on `127.0.0.1:5672` (3 tests).
