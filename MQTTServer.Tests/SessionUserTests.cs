using System.Collections;
using MQTTServer.Services;
using Xunit;

namespace MQTTServer.Tests
{
    public class SessionUserTests
    {
        private static Hashtable Session(bool isSystem, string[] publish, string[] subscribe)
        {
            return new Hashtable
            {
                { "user_id", 1L },
                { "username", "alice" },
                { "is_system", isSystem },
                { "publish_topics", publish },
                { "subscribe_topics", subscribe },
            };
        }

        [Fact]
        public void EmptySession_IsNotSystem()
        {
            // Regression: a system identity must never be inferred from an empty session bag.
            var user = SessionUser.FromSession(new Hashtable());

            Assert.False(user.IsSystem);
            Assert.Empty(user.PublishTopics);
            Assert.Empty(user.SubscribeTopics);
            Assert.False(user.CanPublish("anything"));
            Assert.False(user.CanSubscribe("anything"));
        }

        [Fact]
        public void IsSystemFlag_IsReadFromSession()
        {
            var user = SessionUser.FromSession(Session(true, new string[0], new string[0]));

            Assert.True(user.IsSystem);
            Assert.True(user.CanPublish("any/topic"));
            Assert.True(user.CanSubscribe("any/topic"));
        }

        [Fact]
        public void NonSystemUser_IsRestrictedToItsAcl()
        {
            var user = SessionUser.FromSession(
                Session(false, new[] { "tenant/+/out" }, new[] { "tenant/1/in" }));

            Assert.True(user.CanPublish("tenant/1/out"));
            Assert.False(user.CanPublish("tenant/1/secret"));

            Assert.True(user.CanSubscribe("tenant/1/in"));
            Assert.False(user.CanSubscribe("tenant/2/in"));
        }

        [Fact]
        public void Session_ParsesIdsAndUsername()
        {
            var user = SessionUser.FromSession(new Hashtable
            {
                { "user_id", 42L },
                { "tenant_id", 7L },
                { "username", "bob" },
            });

            Assert.Equal(42L, user.UserId);
            Assert.Equal(7L, user.TenantId);
            Assert.Equal("bob", user.Username);
        }
    }
}
