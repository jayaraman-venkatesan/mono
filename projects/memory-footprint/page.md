Libraries that sit under every request, such as an event store's database layer or a Kafka client, multiply any waste they carry by every message a system handles. This project measures how much memory those libraries allocate and hold, cuts it in forks, and proves each cut with an A/B run that pins both versions by commit.

The first target is Marten over Npgsql, the event store behind an Orleans platform. The second is librdkafka, which the .NET, Python, Go and JavaScript Kafka clients all wrap.
