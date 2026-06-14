using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MQTTnet.Protocol;
using MQTTnet.Server;
using MQTTServer.Backend;
using PubSubServer.Client;
using PubSubServer.Redis;
using System;
using System.Collections;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace MQTTServer.Services
{
    public class MqttEventHandler
    {
        private const int _maxPayloadBytes = 8 * 1024 * 1024;

        private readonly IPubSubService _pubSub;
        private readonly IQueueClient _queue;
        private readonly IMqttUserStore _userStore;
        private readonly ILogger<MqttEventHandler> _logger;
        private readonly bool _publishRedisPubSub;
        private readonly bool _publishRedisQueue;
        private readonly string[] _pubSubTopics;
        private readonly string[] _queueTopics;

        public MqttEventHandler(IServiceProvider serviceProvider)
        {
            _pubSub = serviceProvider.GetService<IPubSubService>();
            _userStore = serviceProvider.GetRequiredService<IMqttUserStore>();
            _logger = serviceProvider.GetRequiredService<ILogger<MqttEventHandler>>();
            //_userProvider = serviceProvider.GetRequiredService<UserProvider>();
            bool.TryParse(Environment.GetEnvironmentVariable("USE_REDIS_QUEUE"), out var useRedisQueue);
            bool.TryParse(Environment.GetEnvironmentVariable("PUBLISH_REDIS_PUBSUB"), out var publishRedisPubSub);
            bool.TryParse(Environment.GetEnvironmentVariable("PUBLISH_REDIS_QUEUE"), out var publishRedisQueue);
            if (useRedisQueue)
            {
                _queue = serviceProvider.GetService<IQueueClient>();
            }

            _publishRedisPubSub = publishRedisPubSub;
            _publishRedisQueue = publishRedisQueue;

            if (publishRedisPubSub)
            {
                _pubSubTopics = _parseTopics(Environment.GetEnvironmentVariable("PROCESS_PUBSUB_TOPICS"));
            }

            if (publishRedisQueue)
            {
                _queueTopics = _parseTopics(Environment.GetEnvironmentVariable("PROCESS_QUEUE_TOPICS"));
            }
        }

        private static string[] _parseTopics(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return Array.Empty<string>();
            }
            return value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        }

        private static bool _matchesTopicFilter(string[] topics, string topic)
        {
            if (topics == null || !topics.Any())
            {
                return true;
            }
            return topics.Contains(topic) || topics.Any(x => TopicChecker.Regex(x, topic));
        }

        #region MqttEventHandler

        public async Task OnClientConnectedAsync(ClientConnectedEventArgs eventArgs)
        {
            if (_pubSub != null)
            {
                await _pubSub.PublishAsync("mqtt/connected", new
                {
                    eventArgs.ClientId,
                    eventArgs.Endpoint,
                    eventArgs.AuthenticationMethod,
                    ProtocolVersion = eventArgs.ProtocolVersion.ToString(),
                    eventArgs.UserName,
                    eventArgs.SessionItems
                });
            }
        }

        public async Task OnClientDisconnectedAsync(ClientDisconnectedEventArgs eventArgs)
        {
            if (_pubSub != null)
            {
                await _pubSub.PublishAsync("mqtt/disconnected", new
                {
                    eventArgs.ClientId,
                    eventArgs.Endpoint,
                    eventArgs.ReasonString,
                    eventArgs.DisconnectType,
                    eventArgs.ReasonCode,
                    eventArgs.SessionItems
                });
            }
        }

        public Task OnClientAcknowledgedPublishPacketAsync(ClientAcknowledgedPublishPacketEventArgs eventArgs)
        {
            return Task.CompletedTask;
        }

        public async Task OnInterceptingPublishAsync(InterceptingPublishEventArgs eventArgs)
        {
            var func = async (InterceptingPublishEventArgs e) =>
            {
                if (e.ApplicationMessage.PayloadSegment.Count > _maxPayloadBytes)
                {
                    return;
                }

                if (_pubSub != null && _publishRedisPubSub
                    && _matchesTopicFilter(_pubSubTopics, e.ApplicationMessage.Topic))
                {
                    await _pubSub.PublishAsync("mqtt/publish", new
                    {
                        e.ClientId,
                        e.ApplicationMessage.Topic,
                        Payload = Encoding.UTF8.GetString(e.ApplicationMessage.PayloadSegment.ToArray()),
                        e.ApplicationMessage.QualityOfServiceLevel,
                        e.SessionItems
                    });
                }

                if (_queue != null && _publishRedisQueue
                    && _matchesTopicFilter(_queueTopics, e.ApplicationMessage.Topic))
                {
                    await _queue.PushAsync("mqtt/queue", new
                    {
                        e.ClientId,
                        e.ApplicationMessage.Topic,
                        Payload = Encoding.UTF8.GetString(e.ApplicationMessage.PayloadSegment.ToArray()),
                        e.ApplicationMessage.QualityOfServiceLevel,
                        e.SessionItems
                    });
                }
            };

            var user = SessionUser.FromSession(eventArgs.SessionItems);
            if (user.CanPublish(eventArgs.ApplicationMessage.Topic))
            {
                eventArgs.ProcessPublish = true;
                await func(eventArgs);
                return;
            }

            eventArgs.ProcessPublish = false;
        }

        public Task OnLoadingRetainedMessageAsync(LoadingRetainedMessagesEventArgs eventArgs)
        {
            return Task.CompletedTask;
        }

        public Task OnRetainedMessageChangedAsync(RetainedMessageChangedEventArgs eventArgs)
        {
            return Task.CompletedTask;
        }

        public Task OnRetainedMessagesClearedAsync(EventArgs eventArgs)
        {
            return Task.CompletedTask;
        }

        public async Task OnClientSubscribedTopicAsync(ClientSubscribedTopicEventArgs eventArgs)
        {
            if (_pubSub != null)
            {
                await _pubSub.PublishAsync("mqtt/subscribed", new
                {
                    eventArgs.ClientId,
                    eventArgs.TopicFilter.Topic,
                    eventArgs.TopicFilter.QualityOfServiceLevel,
                    eventArgs.TopicFilter.RetainHandling,
                    eventArgs.SessionItems
                });
            }
        }

        public async Task OnClientUnsubscribedTopicAsync(ClientUnsubscribedTopicEventArgs eventArgs)
        {
            if (_pubSub != null)
            {
                await _pubSub.PublishAsync("mqtt/unsubscribed", new
                {
                    eventArgs.ClientId,
                    eventArgs.TopicFilter,
                    eventArgs.SessionItems
                });
            }
        }

        public Task OnInterceptingSubscriptionAsync(InterceptingSubscriptionEventArgs eventArgs)
        {
            var user = SessionUser.FromSession(eventArgs.SessionItems);
            eventArgs.ProcessSubscription = user.CanSubscribe(eventArgs.TopicFilter.Topic);
            return Task.CompletedTask;
        }

        public async Task ValidateConnectionAsync(ValidatingConnectionEventArgs eventArgs)
        {
            if (string.IsNullOrWhiteSpace(eventArgs.Password))
            {
                eventArgs.ReasonCode = MqttConnectReasonCode.BadUserNameOrPassword;
                return;
            }

            var user = await _userStore.FindByUsernameAsync(eventArgs.UserName);
            if (user == null)
            {
                if (_pubSub != null)
                {
                    await _pubSub.PublishAsync("mqtt/invaliduser", new
                    {
                        eventArgs.ClientId,
                        eventArgs.UserName,
                        eventArgs.SessionItems
                    });
                }
                eventArgs.ReasonCode = MqttConnectReasonCode.BadUserNameOrPassword;
                return;
            }

            var authenticted = _userStore.CanAuthenticate(user, eventArgs.Password);
            if (!authenticted)
            {
                if (_pubSub != null)
                {
                    await _pubSub.PublishAsync("mqtt/invalidpassword", new
                    {
                        eventArgs.ClientId,
                        eventArgs.UserName,
                        eventArgs.SessionItems
                    });
                }
                eventArgs.ReasonCode = MqttConnectReasonCode.BadUserNameOrPassword;
                return;
            }

            if (user.CustomProperties != null)
            {
                foreach (var key in user.CustomProperties.Keys)
                {
                    if (!eventArgs.SessionItems.Contains(key))
                    {
                        eventArgs.SessionItems.Add(key, user.CustomProperties[key]);
                    }
                }
            }

            eventArgs.SessionItems.Add("user_id", user.Id);
            eventArgs.SessionItems.Add("username", user.UserName);
            eventArgs.SessionItems.Add("is_system", user.IsSystem);
            if (user.TenantId.HasValue)
            {
                eventArgs.SessionItems.Add("tenant_id", user.TenantId.Value);
            }
            eventArgs.SessionItems.Add("subscribe_topics", user.SubscribeTopics.Select(x => x.Topic).ToArray());
            eventArgs.SessionItems.Add("publish_topics", user.PublishTopics.Select(x => x.Topic).ToArray());

            eventArgs.ReasonCode = MqttConnectReasonCode.Success;
            _logger.LogInformation("Client '{ClientId}' authenticated as '{UserName}'. Accepting.", eventArgs.ClientId, user.UserName);
        }

        #endregion
    }

    public class SessionUser
    {
        public long? UserId { get; set; }
        public long? TenantId { get; set; }
        public string Username { get; set; }
        public bool IsSystem { get; set; }
        public string[] PublishTopics { get; set; }
        public string[] SubscribeTopics { get; set; }

        public bool CanPublish(string topic)
        {
            return IsSystem
                || PublishTopics.Contains(topic)
                || PublishTopics.Any(x => TopicChecker.Regex(x, topic));
        }

        public bool CanSubscribe(string topic)
        {
            return IsSystem
                || SubscribeTopics.Contains(topic)
                || SubscribeTopics.Any(x => TopicChecker.Regex(x, topic));
        }

        public static SessionUser FromSession(IDictionary sessionItems)
        {
            long? userId = null;
            long? tenantId = null;
            if (long.TryParse(sessionItems["user_id"]?.ToString(), out var _userId))
            {
                userId = _userId;
            }

            if (long.TryParse(sessionItems["tenant_id"]?.ToString(), out var _tenantId))
            {
                tenantId = _tenantId;
            }

            var isSystem = sessionItems["is_system"] is bool flag && flag;

            return new SessionUser()
            {
                UserId = userId,
                TenantId = tenantId,
                IsSystem = isSystem,
                Username = sessionItems["username"]?.ToString(),
                SubscribeTopics = sessionItems["subscribe_topics"] as string[] ?? new string[0],
                PublishTopics = sessionItems["publish_topics"] as string[] ?? new string[0]
            };
        }
    }

    internal class _MqttEventHandler
    {
        #region Properties

        private IServiceProvider _serviceProvider { get; set; }

        #endregion

        #region Constructor

        public _MqttEventHandler(IServiceProvider serviceProvider)
        {
            _serviceProvider = serviceProvider;
        }

        #endregion

        #region Events

        public async Task OnClientConnectedAsync(ClientConnectedEventArgs eventArgs)
        {
            await _handleAsync(async handler =>
                await handler.OnClientConnectedAsync(eventArgs)
            , _getUserId(eventArgs.SessionItems), _getTenantId(eventArgs.SessionItems));
        }

        public async Task OnClientDisconnectedAsync(ClientDisconnectedEventArgs eventArgs)
        {
            await _handleAsync(async handler =>
                await handler.OnClientDisconnectedAsync(eventArgs)
            , _getUserId(eventArgs.SessionItems), _getTenantId(eventArgs.SessionItems));
        }

        public async Task OnClientAcknowledgedPublishPacketAsync(ClientAcknowledgedPublishPacketEventArgs eventArgs)
        {
            await _handleAsync(async handler =>
                await handler.OnClientAcknowledgedPublishPacketAsync(eventArgs)
            , _getUserId(eventArgs.SessionItems), _getTenantId(eventArgs.SessionItems));
        }

        public async Task OnInterceptingPublishAsync(InterceptingPublishEventArgs eventArgs)
        {
            await _handleAsync(async handler =>
                await handler.OnInterceptingPublishAsync(eventArgs)
            , _getUserId(eventArgs.SessionItems), _getTenantId(eventArgs.SessionItems));
        }

        public async Task OnLoadingRetainedMessageAsync(LoadingRetainedMessagesEventArgs eventArgs)
        {
            await _handleAsync(async handler =>
                await handler.OnLoadingRetainedMessageAsync(eventArgs)
            );
        }

        public async Task OnRetainedMessageChangedAsync(RetainedMessageChangedEventArgs eventArgs)
        {
            await _handleAsync(async handler =>
                await handler.OnRetainedMessageChangedAsync(eventArgs)
            );
        }

        public async Task OnRetainedMessagesClearedAsync(EventArgs eventArgs)
        {
            await _handleAsync(async handler =>
                 await handler.OnRetainedMessagesClearedAsync(eventArgs)
             );
        }

        public async Task OnInterceptingSubscriptionAsync(InterceptingSubscriptionEventArgs eventArgs)
        {
            await _handleAsync(async handler =>
                 await handler.OnInterceptingSubscriptionAsync(eventArgs)
             , _getUserId(eventArgs.SessionItems), _getTenantId(eventArgs.SessionItems));
        }

        public async Task OnClientSubscribedTopicAsync(ClientSubscribedTopicEventArgs eventArgs)
        {
            await _handleAsync(async handler =>
                 await handler.OnClientSubscribedTopicAsync(eventArgs)
             , _getUserId(eventArgs.SessionItems), _getTenantId(eventArgs.SessionItems));
        }

        public async Task OnClientUnsubscribedTopicAsync(ClientUnsubscribedTopicEventArgs eventArgs)
        {
            await _handleAsync(async handler =>
                 await handler.OnClientUnsubscribedTopicAsync(eventArgs)
             , _getUserId(eventArgs.SessionItems), _getTenantId(eventArgs.SessionItems));
        }

        public async Task ValidateConnectionAsync(ValidatingConnectionEventArgs eventArgs)
        {

            await _handleAsync(async handler =>
                await handler.ValidateConnectionAsync(eventArgs)
            );
        }

        #endregion

        #region Helper

        private long? _getUserId(IDictionary obj)
        {
            if (obj["user_id"] is long)
            {
                return (long)obj["user_id"];
            }
            return null;
        }

        private long? _getTenantId(IDictionary obj)
        {
            if (obj["tenant_id"] is long)
            {
                return (long)obj["tenant_id"];
            }
            return null;
        }

        private async Task _handleAsync(Func<MqttEventHandler, Task> action, long? userId = null, long? tenantId = null)
        {
            using (var scope = _serviceProvider.CreateScope())
            {
                if (userId.HasValue)
                {
                    var userProvider = scope.ServiceProvider.GetRequiredService<UserProvider>();
                    userProvider.UserId = userId;
                }

                if (tenantId.HasValue)
                {
                    var tenantProvider = scope.ServiceProvider.GetRequiredService<TenantProvider>();
                    tenantProvider.TenantId = tenantId;
                }

                var handler = scope.ServiceProvider.GetRequiredService<MqttEventHandler>();
                await action(handler);
            }
        }

        #endregion
    }
}
