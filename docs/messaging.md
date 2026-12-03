# Messaging

Integration events go through a **message broker**: the app sends each event to the broker, and receives the events it handles from its own queue. Other services can receive them too. Domain events never go through the broker; they always run in the app, before the commit.

How to publish and handle events is in [integration-events.md](integration-events.md).

<!--#if (rabbitmq)-->
## RabbitMQ

The AppHost runs RabbitMQ in a container with the management UI (`AddRabbitMQ("messaging")`); the API gets its connection string as `ConnectionStrings:messaging`. The code is in `Infrastructure/IntegrationEvents/RabbitMq/`, with the official client (`RabbitMQ.Client`, Apache 2.0 / MPL 2.0) through its Aspire integration.

### Topology

The app declares it the first time it publishes or receives:

| What | Name (setting) | Kind |
|---|---|---|
| Where the app publishes | `cleanslices-events` (`Messaging:Topic`) | durable topic exchange |
| Where the app receives | `cleanslices-api` (`Messaging:Subscription`) | quorum queue, one binding per integration event the app has a handler for (the routing key is the event's name) |
| Where failed messages end up | `cleanslices-api.dead-letter` | quorum queue, through a fanout exchange of the same name |

- **The delivery limit and the dead-letter exchange are fixed when the queue is created.** If you change `Messaging:MaxDeliveries` after that, the app stops at startup with an error that names the queue. Delete the queue (move its messages out first), and the app creates it again with the new limit.
- **Bindings are only ever added.** When an event loses its last handler, its binding stays: remove it in the management UI.

### Sending and receiving

- **Sending** waits for the broker's confirmation (publisher confirms), and messages are persistent. Channels are reused between messages.
- **Receiving**: a background service (`RabbitMqConsumer`) runs the event's handlers and acknowledges the message once they all succeed. It has a connection of its own: when memory or disk runs low, RabbitMQ blocks the connections that publish, and acknowledgements sent on one of those would wait as well.
- **When RabbitMQ can't be reached**, at startup or later, the API keeps running and the health check reports RabbitMQ as unhealthy. The consumer tries again after 1 s, doubling the wait up to 30 s.
- **When a handler fails**, the message goes back to the queue and is delivered again, right away. The queue counts deliveries: after `Messaging:MaxDeliveries` (5 by default) the message goes to the dead-letter queue. There is no delay between deliveries.
- **A message that can't be read** (an event name the app doesn't know, a payload that isn't valid JSON, a message ID that isn't a GUID) goes to the dead-letter queue at once.
- **When the app stops**, the consumer stops taking messages. A handler that's still running is cancelled, and its message is delivered again later.
- **Dead-lettering is at most once**, as quorum queues do it by default: if a RabbitMQ node fails while it moves a message, that message can be lost. RabbitMQ's at-least-once dead-lettering (`x-dead-letter-strategy`) also needs `x-overflow=reject-publish`, which refuses new messages while the queue is full. The template leaves both off.
- Look at the dead-letter queue in the management UI (the RabbitMQ resource in the Aspire dashboard). To retry messages from it, move them back to the queue with a shovel (the `rabbitmq_shovel_management` plugin adds *Move messages* to the UI) or your own tool.

<!--#endif-->
<!--#if (servicebus)-->
## Azure Service Bus

The AppHost runs the Service Bus **emulator** (`AddAzureServiceBus("messaging").RunAsEmulator()`) and declares the topic and the subscription there: the emulator can't create them at run time. The emulator keeps its state in a SQL Server container of its own, which Aspire starts with it, so the first start takes a while. The API gets its connection string as `ConnectionStrings:messaging`. The code is in `Infrastructure/IntegrationEvents/ServiceBus/`, with the official client (`Azure.Messaging.ServiceBus`, MIT) through its Aspire integration.

To run against a real namespace instead of the emulator, set `ConnectionStrings:messaging` in the AppHost's user secrets, as for the database. The topic and the subscription must already exist there.

### Topology

| What | Name (setting) | Kind |
|---|---|---|
| Where the app publishes | `cleanslices-events` (`Messaging:Topic`) | topic |
| Where the app receives | `cleanslices-api` (`Messaging:Subscription`) | subscription of the topic, receiving every message |
| Where failed messages end up | the subscription's dead-letter queue | built into Service Bus |

The app doesn't create them: the AppHost declares them, with the topic's duplicate detection and the subscription's `MaxDeliveryCount`. The AppHost also passes their names to the API (`Messaging__Topic`, `Messaging__Subscription`), so the two can't drift apart.

### Sending and receiving

- **Sending**: when `SendMessageAsync` returns, Service Bus has the message. The topic has **duplicate detection** on: a message sent again with the same ID within the detection window (10 minutes by default in Azure) is dropped.
- **Receiving**: a background service (`ServiceBusConsumer`, a `ServiceBusProcessor`) runs the event's handlers and completes the message once they all succeed. Messages are not fetched ahead (`Messaging:Prefetch` is 0): Service Bus locks a message when it's fetched, and messages waiting in the app would use up their lock.
- **When a handler fails**, the message is abandoned and delivered again. After the subscription's `MaxDeliveryCount` (5, set in the AppHost) Service Bus moves it to the dead-letter queue.
- **A message that can't be read** (an event name the app doesn't know, a payload that isn't valid JSON, a message ID that isn't a GUID) goes to the dead-letter queue at once.
- **When the app stops**, a handler that's still running is cancelled, and its message is released so it can be delivered again right away, without waiting for its lock to expire.
- **The health check** (`/health`) reads the subscription. It reports Service Bus as unhealthy when it can't be reached, or when the topic or the subscription doesn't exist.
- In Azure, look at the dead-letter queue with the portal's Service Bus Explorer. The emulator has no UI: read it with the SDK (`ServiceBusReceiverOptions.SubQueue = SubQueue.DeadLetter`), as the tests do.
- **License**: Service Bus is a paid Azure service. The emulator and its SQL Server container run under Microsoft's licenses (`ACCEPT_EULA`), which the AppHost and the tests accept for you; they're for development only.

### Moving to Azure

- **Tier**: topics need the Standard tier or higher. Aspire provisions a Standard namespace by default.
- **With Aspire's provisioning** (`azd up`, `aspire deploy`): the namespace, the topic and the subscription declared in the AppHost are created with their properties. The API connects with its managed identity, which gets the **Azure Service Bus Data Owner** role on the namespace. The app only sends and receives, so you can narrow that to Data Sender and Data Receiver with `api.WithRoleAssignments(messaging, ServiceBusBuiltInRole.AzureServiceBusDataSender, ServiceBusBuiltInRole.AzureServiceBusDataReceiver)`.
- **With a namespace you already have**: `messaging.PublishAsExisting(name, resourceGroup)` in the AppHost. Without Aspire, set `ConnectionStrings:messaging` on the API: either a connection string with a key, or just the namespace (`your-namespace.servicebus.windows.net`), which connects through `DefaultAzureCredential`. Then give that identity the Data Sender and Data Receiver roles yourself, and create the topic (with duplicate detection) and the subscription (`MaxDeliveryCount` 5) under the names in the `Messaging` settings.
- See [Aspire's Service Bus integration](https://aspire.dev/integrations/cloud/azure/azure-service-bus) for the details.

<!--#endif-->
## The message

| Part | Value |
|---|---|
| Body | The event as JSON (camelCase) |
<!--#if (servicebus)-->
| Subject | The event's name: the class name, or `[IntegrationEventName("...")]` |
<!--#else-->
| Type | The event's name: the class name, or `[IntegrationEventName("...")]`; also the routing key |
<!--#endif-->
<!--#if (outbox)-->
| Message ID | The outbox row's ID, the same on every redelivery |
<!--#else-->
| Message ID | A new ID per event, the same on every redelivery |
<!--#endif-->
<!--#if (servicebus)-->
| `traceparent` application property | The trace of the request that published it, so the dashboard shows the handling in the same trace |
<!--#else-->
| `traceparent` header | The trace of the request that published it, set by `RabbitMQ.Client`. The dashboard shows publishing, delivery and handling in that trace. |
<!--#endif-->

<!--#if (servicebus)-->
A service that only wants some events adds its own subscription to this app's topic, with a filter on `Subject`.

Another service that sends events to this app must use the same format: the event's name as `Subject`, and a GUID as the message ID. Anything else goes to the dead-letter queue.
<!--#else-->
A service that only wants some events binds its own queue to this app's exchange with their names.

Another service that sends events to this app must use the same format: the event's name as `Type` and routing key, and a GUID as the message ID. Anything else goes to the dead-letter queue.
<!--#endif-->

<!--#if (outbox)-->
## With the outbox

The outbox sends each stored event to the broker and marks it processed once the broker confirms. If the broker can't be reached, the outbox retries later (see [outbox.md](outbox.md)): no event is lost, even when the broker is down while the data is saved.
<!--#else-->
## Without the outbox

An event published during a save (from a domain event handler) is sent once that save commits (`AfterCommitPublisher`, through `IAfterCommit`), and never for a save that failed. An event published outside a save (in an endpoint or a background job, with no data to wait for) is sent at once, and a failure reaches the caller. **If the broker can't be reached when a committed save's event is sent, or the app stops right after the commit, the event is lost** (the failure is logged). Add the outbox when every event must arrive.

The request waits while a committed save's events are sent, so the broker's response time adds to it. The wait is at most `Messaging:PublishTimeout` (5 s) per event, so a broker that blocks publishers (low memory or disk) or can't be reached can't hold a request: past that time the request stops waiting, the failure is logged, and the event counts as lost (a send that's still under way can arrive later).
<!--#endif-->

## Settings

All optional, in the `Messaging` section of `appsettings.json`; the defaults are in `IntegrationEvents/Broker/BrokerOptions.cs`. A value out of range stops the app at startup.

| Setting | Default |
|---|---|
| `Topic` | `cleanslices-events` |
| `Subscription` | `cleanslices-api` |
<!--#if (servicebus)-->
| `MaxDeliveries` | 5; not used by Service Bus, where it's the subscription's `MaxDeliveryCount`, set in the AppHost |
| `Prefetch` | 0: none fetched ahead. If you raise it, the subscription's lock duration (1 minute) must cover handling every message fetched ahead. |
<!--#else-->
| `MaxDeliveries` | 5, at least 1; only applies when the queue is created (see [Topology](#topology)) |
| `Prefetch` | 10 messages fetched ahead, at least 1; they're handled one at a time |
<!--#endif-->
<!--#if (!outbox)-->
| `PublishTimeout` | 5 s (`00:00:05`): how long an event sent after a commit may wait for the broker |
<!--#endif-->

## Trade-offs

<!--#if (inbox)-->
- **At least once**: a message can be delivered more than once (a failing handler, a consumer that stops before acknowledging). The inbox makes each handler run once per message.
<!--#else-->
- **At least once**: a message can be delivered more than once (a failing handler, a consumer that stops before acknowledging). Handlers must tolerate it, or add the inbox.
<!--#endif-->
- Integration events are public contracts once other services receive them: add fields, never rename or remove them.
- Redeliveries are immediate; a handler that fails because something is briefly down uses up its deliveries quickly. Retry inside the handler for that, or let the dead-letter queue collect them.
- **Rolling deploys**: old and new instances receive from the same queue (or subscription). A new event that only the new version knows can reach an old instance, which sends it to the dead-letter queue. Release the event class and its handler first, and start publishing the event in a later release.
