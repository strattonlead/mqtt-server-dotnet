using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using MQTTnet;
using MQTTnet.Server;
using MQTTServer.Client;
using PubSubServer.Redis;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace MQTTServer.Services
{
    public class RedisAckBackgroundService : BackgroundService
    {
        #region Properties

        private MqttServer _mqttServer { get; set; }
        private readonly bool _useRedisAck;
        private readonly IPubSubService _pubSub;
        private readonly ILogger<RedisAckBackgroundService> _logger;

        #endregion

        #region Constructor

        public RedisAckBackgroundService(IServiceProvider serviceProvider)
        {
            _mqttServer = serviceProvider.GetRequiredService<MqttServer>();
            _logger = serviceProvider.GetRequiredService<ILogger<RedisAckBackgroundService>>();
            if (bool.TryParse(Environment.GetEnvironmentVariable("USE_REDIS_ACK"), out var useRedisAck) && useRedisAck)
            {
                _pubSub = serviceProvider.GetService<IPubSubService>();
                _useRedisAck = _pubSub != null;
                if (_pubSub == null)
                {
                    _logger.LogWarning("USE_REDIS_ACK is enabled but Redis is not configured (USE_REDIS). The ack relay is disabled.");
                }
            }
        }

        #endregion

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_useRedisAck)
            {
                return;
            }

            try
            {
                await _pubSub.SubscribeAsync<AckMessage>("mqtt/ack", async ackMessage =>
                 {
                     var message = new MqttApplicationMessageBuilder()
                         .WithTopic(ackMessage.AckTopic)
                         .WithPayload(ackMessage.AckId)
                         .Build();

                     await _mqttServer.InjectApplicationMessage(
                         new InjectedMqttApplicationMessage(message)
                         {
                             SenderClientId = ackMessage.ClientId
                         });

                 }, stoppingToken);
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Failed to subscribe to the Redis ack channel.");
            }
        }
    }
}
