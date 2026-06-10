# Redis Events 

mqtt/connected

mqtt/disconnected

mqtt/subscribed

mqtt/unsubscribed

mqtt/publish

mqtt/invaliduser

mqtt/invalidpassword

# Env Vars

USE_POSTGRES

POSTGRES_CONNECTION_STRING

USE_REDIS

USE_REDIS_QUEUE

USE_REDIS_ACK

PUBLISH_REDIS_PUBSUB

PUBLISH_REDIS_QUEUE

PROCESS_PUBSUB_TOPICS (space-separated topic filters; empty/unset = all topics)

PROCESS_QUEUE_TOPICS (space-separated topic filters; empty/unset = all topics)

REDIS_DEFAULT_CHANNEL

REDIS_CONNECTION_STRING

USE_UI

ADMIN_USERNAME (required to log in to the admin UI when USE_UI is enabled)

ADMIN_PASSWORD (required to log in to the admin UI when USE_UI is enabled)

USE_CERT

X509_CERTIFICATE_PATH

CERT_PEM_PATH

KEY_PEM_PATH

# Notes

Passwords are stored as salted PBKDF2 (SHA-256) hashes. Credentials created with the
pre-1.1 unsalted-SHA1 scheme are no longer valid and must be recreated.

The "system" user (unrestricted publish/subscribe) is controlled by the `IsSystem`
column on the user table, surfaced into the MQTT session at authentication time.

When `USE_UI` is enabled the admin UI requires authentication via `ADMIN_USERNAME` /
`ADMIN_PASSWORD`; if these are not set, all logins are rejected.