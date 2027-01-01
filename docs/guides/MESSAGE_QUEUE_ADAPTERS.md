# Message queue tests

Files named `*.testforge-mq.json` publish messages and check what arrives. Examples: `examples/mq-rabbitmq`,
`examples/mq-streams`.

```json
{ "broker": { "type": "kafka", "url": "kafka://127.0.0.1:9092" },
  "tests": [ { "name": "order arrives", "queues": ["orders-{{runId}}"],
    "publish": { "routingKey": "orders-{{runId}}", "body": { "orderId": 42 } },
    "expect": { "queue": "orders-{{runId}}", "timeoutMs": 15000, "json": [ { "path": "$.orderId", "value": 42 } ] } } ] }
```

| `type` | A "queue" is | Default URL |
| --- | --- | --- |
| rabbitmq (default) | a queue | `amqp://127.0.0.1:5672` |
| redis | a stream | `redis://127.0.0.1:6379` |
| kafka | a topic | `kafka://127.0.0.1:9092` |

Brokers are not started by TestForge. Use `{{runId}}` in names so runs never read each other's messages; only what a
run created is removed afterwards. Do not point tests at a production broker.

Kafka: when the URL is an IPv4 address the client stays on IPv4, because a broker published on `127.0.0.1` that
advertises `localhost` is otherwise unreachable on Windows.
