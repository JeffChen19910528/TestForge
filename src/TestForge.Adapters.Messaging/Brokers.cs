using Confluent.Kafka;
using Confluent.Kafka.Admin;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using StackExchange.Redis;
using System.Text;

namespace TestForge.Adapters.Messaging;

public record Message(string Body, IReadOnlyDictionary<string, string> Headers);

/// <summary>The operations a message test needs. Implement this to add another broker.</summary>
public interface IMessageBroker : IAsyncDisposable
{
    /// <summary>Creates the queue if it does not exist. Only queues created here are removed on dispose.</summary>
    Task DeclareQueueAsync(string queue, CancellationToken ct);
    Task BindAsync(string queue, string exchange, string routingKey, CancellationToken ct);
    Task PublishAsync(string exchange, string routingKey, string body, IReadOnlyDictionary<string, string> headers, CancellationToken ct);
    Task<Message?> ReceiveAsync(string queue, TimeSpan timeout, CancellationToken ct);
}

public sealed class RabbitMqBroker : IMessageBroker
{
    private readonly IConnection _connection;
    private IChannel _channel;
    private readonly List<string> _created = [];

    private RabbitMqBroker(IConnection connection, IChannel channel) => (_connection, _channel) = (connection, channel);

    public static async Task<RabbitMqBroker> ConnectAsync(Uri url, CancellationToken ct)
    {
        var factory = new ConnectionFactory { Uri = url, RequestedConnectionTimeout = TimeSpan.FromSeconds(10), AutomaticRecoveryEnabled = false };
        var connection = await factory.CreateConnectionAsync(ct);
        return new RabbitMqBroker(connection, await Channel(connection, ct));
    }

    // Publisher confirms make a rejected or unroutable publish an error instead of silence.
    private static Task<IChannel> Channel(IConnection connection, CancellationToken ct) =>
        connection.CreateChannelAsync(new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), ct);

    public async Task DeclareQueueAsync(string queue, CancellationToken ct)
    {
        try
        {
            await _channel.QueueDeclarePassiveAsync(queue, ct);
        }
        catch (OperationInterruptedException e) when (e.ShutdownReason?.ReplyCode == 404)
        {
            // A failed passive declare closes the channel.
            _channel = await Channel(_connection, ct);
            await _channel.QueueDeclareAsync(queue, durable: false, exclusive: false, autoDelete: false, cancellationToken: ct);
            _created.Add(queue);
        }
    }

    public async Task BindAsync(string queue, string exchange, string routingKey, CancellationToken ct) =>
        await _channel.QueueBindAsync(queue, exchange, routingKey, cancellationToken: ct);

    public async Task PublishAsync(string exchange, string routingKey, string body, IReadOnlyDictionary<string, string> headers, CancellationToken ct)
    {
        var properties = new BasicProperties { Headers = headers.ToDictionary(h => h.Key, h => (object?)h.Value) };
        await _channel.BasicPublishAsync(exchange, routingKey, mandatory: false, properties, Encoding.UTF8.GetBytes(body), ct);
    }

    public async Task<Message?> ReceiveAsync(string queue, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        do
        {
            if (await _channel.BasicGetAsync(queue, autoAck: true, ct) is { } got)
            {
                var headers = got.BasicProperties.Headers?.ToDictionary(h => h.Key, h => h.Value is byte[] b ? Encoding.UTF8.GetString(b) : h.Value?.ToString() ?? "") ?? [];
                return new Message(Encoding.UTF8.GetString(got.Body.Span), headers);
            }
            await Task.Delay(50, ct);
        } while (DateTime.UtcNow < deadline);
        return null;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_channel.IsClosed) _channel = await Channel(_connection, CancellationToken.None);
            foreach (var queue in _created) await _channel.QueueDeleteAsync(queue);
        }
        catch (Exception e) when (e is AlreadyClosedException or OperationInterruptedException or IOException) { }
        await _channel.DisposeAsync();
        await _connection.DisposeAsync();
    }
}

public static class Brokers
{
    /// <summary>Broker type, the URL schemes it accepts and the default address.</summary>
    public static readonly Dictionary<string, (string[] Schemes, string DefaultUrl)> Types = new()
    {
        ["rabbitmq"] = (["amqp", "amqps"], "amqp://guest:guest@127.0.0.1:5672/"),
        ["redis"] = (["redis", "rediss"], "redis://127.0.0.1:6379"),
        ["kafka"] = (["kafka"], "kafka://127.0.0.1:9092")
    };

    public static async Task<IMessageBroker> ConnectAsync(string type, Uri url, CancellationToken ct) => type switch
    {
        "redis" => await RedisStreamBroker.ConnectAsync(url, ct),
        "kafka" => KafkaBroker.Connect(url),
        _ => await RabbitMqBroker.ConnectAsync(url, ct)
    };
}

/// <summary>
/// Redis Streams: a "queue" is a stream key, publishing names it in routingKey, the body is the field "body"
/// and headers are the remaining fields. Only messages added after the stream was listed in "queues" are read.
/// </summary>
public sealed class RedisStreamBroker : IMessageBroker
{
    private readonly ConnectionMultiplexer _redis;
    private readonly Dictionary<string, RedisValue> _position = [];
    private readonly List<string> _created = [];

    private RedisStreamBroker(ConnectionMultiplexer redis) => _redis = redis;
    private IDatabase Database => _redis.GetDatabase();

    public static async Task<RedisStreamBroker> ConnectAsync(Uri url, CancellationToken ct)
    {
        var options = new ConfigurationOptions
        {
            EndPoints = { { url.Host, url.Port > 0 ? url.Port : 6379 } }, Ssl = url.Scheme == "rediss",
            ConnectTimeout = 10_000, SyncTimeout = 10_000, ConnectRetry = 2, AbortOnConnectFail = true
        };
        var user = url.UserInfo.Split(':', 2);
        if (user.Length == 2) (options.User, options.Password) = (user[0].Length == 0 ? null : Uri.UnescapeDataString(user[0]), Uri.UnescapeDataString(user[1]));
        return new RedisStreamBroker(await ConnectionMultiplexer.ConnectAsync(options).WaitAsync(ct));
    }

    public async Task DeclareQueueAsync(string queue, CancellationToken ct)
    {
        if (!await Database.KeyExistsAsync(queue).WaitAsync(ct))
        {
            _created.Add(queue);
            _position[queue] = "0-0";
        }
        else _position[queue] = (await Database.StreamInfoAsync(queue).WaitAsync(ct)).LastGeneratedId;
    }

    public Task BindAsync(string queue, string exchange, string routingKey, CancellationToken ct) =>
        throw new InvalidOperationException("Redis Streams has no bindings.");

    public async Task PublishAsync(string exchange, string routingKey, string body, IReadOnlyDictionary<string, string> headers, CancellationToken ct)
    {
        if (exchange.Length > 0) throw new InvalidOperationException("Redis Streams has no exchanges; name the stream in routingKey.");
        var fields = headers.Select(h => new NameValueEntry(h.Key, h.Value)).Prepend(new NameValueEntry("body", body)).ToArray();
        await Database.StreamAddAsync(routingKey, fields).WaitAsync(ct);
    }

    public async Task<Message?> ReceiveAsync(string queue, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        do
        {
            var entries = await Database.StreamReadAsync(queue, _position.GetValueOrDefault(queue, "0-0"), 1).WaitAsync(ct);
            if (entries.Length > 0)
            {
                _position[queue] = entries[0].Id;
                var fields = entries[0].Values.ToDictionary(v => v.Name.ToString(), v => v.Value.ToString());
                fields.Remove("body", out var body);
                return new Message(body ?? "", fields);
            }
            await Task.Delay(50, ct);
        } while (DateTime.UtcNow < deadline);
        return null;
    }

    public async ValueTask DisposeAsync()
    {
        try { foreach (var stream in _created) await Database.KeyDeleteAsync(stream); }
        catch (Exception e) when (e is RedisException or TimeoutException) { }
        await _redis.DisposeAsync();
    }
}

/// <summary>
/// Kafka: a "queue" is a topic, publishing names it in routingKey. A topic listed in "queues" is created when
/// missing (and removed afterwards); only messages produced after that are read.
/// </summary>
public sealed class KafkaBroker : IMessageBroker
{
    private readonly string _servers;
    private readonly BrokerAddressFamily? _family;
    private readonly IAdminClient _admin;
    private readonly IProducer<Null, string> _producer;
    private readonly Dictionary<string, IConsumer<Ignore, string>> _consumers = [];
    private readonly List<string> _created = [];

    private KafkaBroker(string servers)
    {
        _servers = servers;
        // A broker usually advertises "localhost". When the user gave an IPv4 address, stay on IPv4: otherwise the
        // advertised name can resolve to ::1, where a broker published on 127.0.0.1 only (Docker) is not listening.
        _family = System.Net.IPAddress.TryParse(servers.Split(':')[0], out var address)
            && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? BrokerAddressFamily.V4 : null;
        _admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = servers, BrokerAddressFamily = _family }).SetLogHandler((_, _) => { }).Build();
        _producer = new ProducerBuilder<Null, string>(new ProducerConfig { BootstrapServers = servers, BrokerAddressFamily = _family, MessageTimeoutMs = 10_000, Acks = Acks.All })
            .SetLogHandler((_, _) => { }).Build();
    }

    public static KafkaBroker Connect(Uri url)
    {
        var broker = new KafkaBroker($"{url.Host}:{(url.Port > 0 ? url.Port : 9092)}");
        // Fails here, with a clear error, when nothing answers.
        broker._admin.GetMetadata(TimeSpan.FromSeconds(10));
        return broker;
    }

    public async Task DeclareQueueAsync(string queue, CancellationToken ct)
    {
        var known = _admin.GetMetadata(TimeSpan.FromSeconds(10)).Topics.Any(t => t.Topic == queue && t.Error.Code == ErrorCode.NoError);
        if (!known)
        {
            await _admin.CreateTopicsAsync([new TopicSpecification { Name = queue, NumPartitions = 1, ReplicationFactor = 1 }]).WaitAsync(ct);
            _created.Add(queue);
        }
        Consumer(queue);
    }

    private IConsumer<Ignore, string> Consumer(string topic)
    {
        if (_consumers.TryGetValue(topic, out var existing)) return existing;
        var consumer = new ConsumerBuilder<Ignore, string>(new ConsumerConfig
        {
            BootstrapServers = _servers, BrokerAddressFamily = _family, GroupId = "testforge-" + Guid.NewGuid().ToString("N"), EnableAutoCommit = false
        }).SetLogHandler((_, _) => { }).Build();
        // Explicit assignment at the current end: no group rebalance, and nothing older is read.
        var metadata = _admin.GetMetadata(topic, TimeSpan.FromSeconds(10)).Topics.Single();
        for (var attempt = 0; metadata.Partitions.Count == 0 && attempt < 50; attempt++)
        {
            Thread.Sleep(100);
            metadata = _admin.GetMetadata(topic, TimeSpan.FromSeconds(10)).Topics.Single();
        }
        consumer.Assign(metadata.Partitions.Select(p =>
        {
            var at = new TopicPartition(topic, p.PartitionId);
            return new TopicPartitionOffset(at, consumer.QueryWatermarkOffsets(at, TimeSpan.FromSeconds(10)).High);
        }).ToList());
        return _consumers[topic] = consumer;
    }

    public Task BindAsync(string queue, string exchange, string routingKey, CancellationToken ct) =>
        throw new InvalidOperationException("Kafka has no bindings.");

    public async Task PublishAsync(string exchange, string routingKey, string body, IReadOnlyDictionary<string, string> headers, CancellationToken ct)
    {
        if (exchange.Length > 0) throw new InvalidOperationException("Kafka has no exchanges; name the topic in routingKey.");
        var message = new Message<Null, string> { Value = body, Headers = [] };
        foreach (var (key, value) in headers) message.Headers.Add(key, System.Text.Encoding.UTF8.GetBytes(value));
        await _producer.ProduceAsync(routingKey, message, ct);
    }

    public async Task<Message?> ReceiveAsync(string queue, TimeSpan timeout, CancellationToken ct)
    {
        var consumer = Consumer(queue);
        var deadline = DateTime.UtcNow + timeout;
        do
        {
            ct.ThrowIfCancellationRequested();
            if (await Task.Run(() => consumer.Consume(TimeSpan.FromMilliseconds(100)), ct) is { Message: { } message })
                return new Message(message.Value ?? "", message.Headers?.ToDictionary(h => h.Key, h => System.Text.Encoding.UTF8.GetString(h.GetValueBytes())) ?? []);
        } while (DateTime.UtcNow < deadline);
        return null;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var consumer in _consumers.Values) { consumer.Close(); consumer.Dispose(); }
        try { if (_created.Count > 0) await _admin.DeleteTopicsAsync(_created); }
        catch (KafkaException) { }
        _producer.Dispose();
        _admin.Dispose();
    }
}
