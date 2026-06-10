using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MQTTServer.Backend;
using Xunit;

namespace MQTTServer.Tests
{
    public class MqttUserStoreTests
    {
        private static IServiceProvider BuildProvider()
        {
            var dbName = Guid.NewGuid().ToString();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<MqttDbContext>(
                o => o.UseInMemoryDatabase(dbName),
                optionsLifetime: ServiceLifetime.Singleton);
            services.AddDbContextFactory<MqttDbContext>(o => o.UseInMemoryDatabase(dbName));
            services.AddScoped<IMqttUserStore, MqttUserStore>();
            return services.BuildServiceProvider();
        }

        [Fact]
        public async Task CreateAsync_StoresPbkdf2Hash_NotPlaintext()
        {
            using var scope = BuildProvider().CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IMqttUserStore>();

            var created = await store.CreateAsync("alice", "s3cret", new List<string> { "a/b" }, new List<string> { "c/d" });

            Assert.NotEqual("s3cret", created.Password);
            Assert.StartsWith("pbkdf2$", created.Password);
        }

        [Fact]
        public async Task CanAuthenticate_AcceptsCorrectPassword_RejectsWrong()
        {
            using var scope = BuildProvider().CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IMqttUserStore>();

            await store.CreateAsync("alice", "s3cret", new List<string> { "a/b" }, new List<string> { "c/d" });
            var user = await store.FindByUsernameAsync("alice");

            Assert.NotNull(user);
            Assert.True(store.CanAuthenticate(user, "s3cret"));
            Assert.False(store.CanAuthenticate(user, "wrong"));
        }

        [Fact]
        public async Task CanAuthenticate_RejectsLegacySha1Hash()
        {
            using var scope = BuildProvider().CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IMqttUserStore>();
            var dbContext = scope.ServiceProvider.GetRequiredService<MqttDbContext>();

            // Simulate a row written by the old unsalted-SHA1 scheme.
            dbContext.MqttUsers.Add(new Backend.Entities.MqttUserEntity
            {
                UserName = "legacy",
                Password = "5baa61e4c9b93f3f0682250b6cf8331b7ee68fd8" // sha1("password")
            });
            await dbContext.SaveChangesAsync();

            var user = await store.FindByUsernameAsync("legacy");
            Assert.False(store.CanAuthenticate(user, "password"));
        }

        [Fact]
        public async Task CanAuthenticateAsync_WorksEndToEnd()
        {
            using var scope = BuildProvider().CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IMqttUserStore>();

            await store.CreateAsync("bob", "pw", null, null);

            Assert.True(await store.CanAuthenticateAsync("bob", "pw"));
            Assert.False(await store.CanAuthenticateAsync("bob", "nope"));
            Assert.False(await store.CanAuthenticateAsync("ghost", "pw"));
        }

        [Fact]
        public async Task CreateAsync_WithNullCustomProperties_DoesNotThrow()
        {
            using var scope = BuildProvider().CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IMqttUserStore>();

            var user = await store.CreateAsync("carol", "pw", null, null, customProperties: null);

            Assert.Null(user.CustomProperties);
        }
    }
}
