using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MQTTServer.Backend.Entities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MQTTServer.Backend
{
    public class MqttUserStore : IMqttUserStore
    {
        private readonly IDbContextFactory<MqttDbContext> _dbContextFactory;
        private readonly MqttDbContext _dbContext;
        private readonly MqttUserStoreOptions _options;
        public MqttUserStore(IServiceProvider serviceProvider)
        {
            _dbContextFactory = serviceProvider.GetRequiredService<IDbContextFactory<MqttDbContext>>();
            _dbContext = serviceProvider.GetRequiredService<MqttDbContext>();
            _options = serviceProvider.GetService<MqttUserStoreOptions>();
        }

        #region IMqttUserStore

        public bool CanAuthenticate(MqttUserEntity mqttUser, string password)
        {
            if (mqttUser == null)
            {
                return false;
            }
            return _verifyPassword(password, mqttUser.Password);
        }

        public async Task<bool> CanAuthenticateAsync(string username, string password)
        {
            return await UseDbContextAsync(async dbContext =>
            {
                var user = await dbContext.MqttUsers.FirstOrDefaultAsync(x => x.UserName == username);
                return _verifyPassword(password, user?.Password);
            });
        }

        public async Task<MqttUserEntity> FindByUsernameAsync(string username)
        {
            return await UseDbContextAsync(async dbContext =>
            {
                var user = await dbContext.MqttUsers.FirstOrDefaultAsync(x => x.UserName == username);
                return _loadTopics(dbContext, user);
            });
        }

        public MqttUserEntity FindById(long? userId)
        {
            return UseDbContext(dbContext =>
            {
                var user = dbContext.MqttUsers.Find(userId);
                return _loadTopics(dbContext, user);
            });
        }

        public async Task<MqttUserEntity> CreateAsync(string username, string password, IList<string> publishTopics, IList<string> subscribeTopics, long? tenantId = null, IDictionary<string, string> customProperties = null, CancellationToken cancellationToken = default)
        {
            var user = new MqttUserEntity()
            {
                UserName = username,
                PublishTopics = publishTopics?.Select(x => new PublishTopicEntity() { Topic = x }).ToList(),
                SubscribeTopics = subscribeTopics?.Select(x => new SubscribeTopicEntity() { Topic = x }).ToList(),
                Password = _hashPassword(password),
                TenantId = tenantId,
                CustomProperties = customProperties != null
                    ? customProperties.ToDictionary(x => x.Key, x => x.Value)
                    : null
            };

            _dbContext.Add(user);
            await _dbContext.SaveChangesAsync(cancellationToken);
            return user;
        }

        public async Task DeleteAsync(long id, CancellationToken cancellationToken = default)
        {
            await UseDbContextAsync(async dbContext =>
           {
               var user = await dbContext.MqttUsers.FindAsync(new object[] { id }, cancellationToken);
               if (user != null)
               {
                   dbContext.Remove(user);
                   await dbContext.SaveChangesAsync(cancellationToken);
               }
           });
        }

        #endregion

        #region Helpers

        protected void UseDbContext(Action<MqttDbContext> action)
        {
            if (_options != null && _options.UseDbContextFactory)
            {
                using (var dbContext = _dbContextFactory.CreateDbContext())
                {
                    action(dbContext);
                }
                return;
            }
            action(_dbContext);
        }

        protected TResult UseDbContext<TResult>(Func<MqttDbContext, TResult> func)
        {
            if (_options != null && _options.UseDbContextFactory)
            {
                using (var dbContext = _dbContextFactory.CreateDbContext())
                {
                    return func(dbContext);
                }
            }
            return func(_dbContext);
        }

        protected async Task UseDbContextAsync(Func<MqttDbContext, Task> func)
        {
            if (_options != null && _options.UseDbContextFactory)
            {
                using (var dbContext = _dbContextFactory.CreateDbContext())
                {
                    await func(dbContext);
                }
                return;
            }
            await func(_dbContext);
        }

        protected async Task<TResult> UseDbContextAsync<TResult>(Func<MqttDbContext, Task<TResult>> func)
        {
            if (_options != null && _options.UseDbContextFactory)
            {
                using (var dbContext = _dbContextFactory.CreateDbContext())
                {
                    return await func(dbContext);
                }
            }
            return await func(_dbContext);
        }

        private MqttUserEntity _loadTopics(MqttDbContext dbContext, MqttUserEntity user)
        {
            if (user != null)
            {
                if (user.PublishTopics == null)
                {
                    dbContext.Entry(user).Collection(x => x.PublishTopics).Load();
                }

                if (user.SubscribeTopics == null)
                {
                    dbContext.Entry(user).Collection(x => x.SubscribeTopics).Load();
                }
            }
            return user;
        }

        #endregion

        #region Password hashing (PBKDF2)

        private const int _saltSize = 16;
        private const int _keySize = 32;
        private const int _iterations = 210_000;
        private const string _hashPrefix = "pbkdf2";

        private static string _hashPassword(string password)
        {
            var salt = RandomNumberGenerator.GetBytes(_saltSize);
            var hash = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(password ?? string.Empty),
                salt,
                _iterations,
                HashAlgorithmName.SHA256,
                _keySize);

            return $"{_hashPrefix}${_iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
        }

        private static bool _verifyPassword(string password, string stored)
        {
            if (string.IsNullOrEmpty(stored))
            {
                return false;
            }

            var parts = stored.Split('$');
            if (parts.Length != 4 || parts[0] != _hashPrefix)
            {
                return false;
            }

            if (!int.TryParse(parts[1], out var iterations) || iterations <= 0)
            {
                return false;
            }

            byte[] salt;
            byte[] expected;
            try
            {
                salt = Convert.FromBase64String(parts[2]);
                expected = Convert.FromBase64String(parts[3]);
            }
            catch (FormatException)
            {
                return false;
            }

            var actual = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(password ?? string.Empty),
                salt,
                iterations,
                HashAlgorithmName.SHA256,
                expected.Length);

            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }

        #endregion
    }

    public class MqttUserStoreOptions
    {
        public bool UseDbContextFactory { get; set; }
    }

    public class MqttUserStoreOptionsBuilder
    {
        internal MqttUserStoreOptions Options { get; set; } = new MqttUserStoreOptions();

        public MqttUserStoreOptionsBuilder UseDbContextFactory()
        {
            Options.UseDbContextFactory = true;
            return this;
        }
    }

    public interface IMqttUserStore
    {
        MqttUserEntity FindById(long? userId);
        Task<MqttUserEntity> FindByUsernameAsync(string username);
        bool CanAuthenticate(MqttUserEntity mqttUser, string password);
        Task<bool> CanAuthenticateAsync(string username, string password);
        Task<MqttUserEntity> CreateAsync(string username, string password, IList<string> publishTopics, IList<string> subscribeTopics, long? tenantId = null, IDictionary<string, string> customProperties = null, CancellationToken cancellationToken = default);
        Task DeleteAsync(long id, CancellationToken cancellationToken = default);
    }
}
