# OpenWish Self-Hosting Guide

This guide provides comprehensive instructions for operators deploying OpenWish in self-hosted environments. OpenWish is designed for self-hosting confidence—you should understand setup, upgrades, backups, and configuration with minimal OpenWish-specific knowledge.

## Prerequisites

### System Requirements

- **Docker** 20.10+ and **Docker Compose** 2.0+ (for Docker deployment)
- **PostgreSQL** 13+ (as the persistent data store)
- **Minimum Hardware**: 512 MB RAM, 1 vCPU, 5 GB storage
- **Recommended Hardware**: 2+ GB RAM, 2+ vCPU, 20 GB storage for typical group usage
- **Network**: Stable internet connection; OpenWish does not require outbound internet except for optional external features (Google sign-in, product metadata import)

### Supported Operating Systems

- Linux (Ubuntu 20.04+, Debian 11+, CentOS 8+)
- macOS (10.14+, Intel or Apple Silicon)
- Windows (Windows Server 2019+, or Windows 10+ with WSL 2)

## Quick Start with Docker Compose

The fastest way to run OpenWish is with Docker Compose, which provisions both PostgreSQL and the OpenWish application.

### Basic Deployment

1. **Create a directory for OpenWish**:
   ```bash
   mkdir -p ~/openwish && cd ~/openwish
   ```

2. **Create `docker-compose.yml`**:
   ```yaml
   version: '3.8'
   
   services:
     database:
       image: postgres:18
       container_name: openwish-postgres
       environment:
         POSTGRES_USER: openwish
         POSTGRES_PASSWORD: "YourStrong!Passw0rd"  # Change this
         POSTGRES_DB: OpenWish
       volumes:
         - openwish-data:/var/lib/postgresql/data
       ports:
         - "127.0.0.1:5432:5432"
       healthcheck:
         test: ["CMD-SHELL", "pg_isready -U openwish"]
         interval: 10s
         timeout: 5s
         retries: 5
       restart: unless-stopped
   
     web:
       image: ghcr.io/mitch-b/openwish-web:latest
       container_name: openwish-web
       environment:
         TZ: America/Chicago  # Change to your timezone
         ConnectionStrings__OpenWish: "Server=database;Port=5432;Database=OpenWish;User Id=openwish;Password=YourStrong!Passw0rd"
         OpenWishSettings__OwnDatabaseUpgrades: "true"
         OpenWishSettings__DataProtectionKeysPath: /key-ring
       volumes:
         - openwish-keys:/key-ring
       ports:
         - "5001:8080"
       depends_on:
         database:
           condition: service_healthy
       restart: unless-stopped
   
   volumes:
     openwish-data:
     openwish-keys:
   ```

3. **Start the services**:
   ```bash
   docker-compose up -d
   ```

4. **Access OpenWish** at `http://localhost:5001`

5. **Create your first account** by clicking "Register" on the login page.

### Sign-in and key storage

Mount a persistent volume at `/key-ring` and set
`OpenWishSettings__DataProtectionKeysPath=/key-ring` as above. The image
prepares this directory for the non-root app user. For a bind mount, give
that user read/write access. Share the same directory across replicas of
one installation, never between installations. Without the setting, ASP.NET
Core uses its default store, which may disappear with the container.

The key files are not encrypted by OpenWish. Use encrypted storage, restrict
access to the app, and protect backups as secrets. Keep old keys when
upgrading. Switching to the new store and application name (`OpenWish`)
or losing the keys signs users out, invalidates open forms and invalidates
outstanding confirmation and password reset links. Reload forms and request
fresh links once after switching. The volume does not persist unsent mail
in the in-memory queue. No database migration is needed.

Google sign-in and password sign-in with **Remember me** survive browser
restarts. The 30-day ticket renews with activity. Sign out on shared devices.

### Upgrading to a Newer Version

1. **Check available versions** at [OpenWish releases](https://github.com/mitch-b/OpenWish/pkgs/container/openwish-web/versions)

2. **Update the image tag** in `docker-compose.yml`:
   ```yaml
   web:
     image: ghcr.io/mitch-b/openwish-web:202610  # Use YYYYMM tag
   ```

3. **Stop and update**:
   ```bash
   docker-compose down
   docker-compose pull
   docker-compose up -d
   ```

4. **Verify the upgrade** in **Administration > Server health**: the version
   should match the new release and the database should be up to date. If it
   lists waiting updates, back up the database and apply them (restart with
   `OpenWishSettings__OwnDatabaseUpgrades=true`).

## Operator Console

Administrators manage the server at **Administration** in the sidebar
(`/admin`). Everyone else sees no link, and the page refuses them. The console
has four sections:

- **Server health**: the running version, applied and waiting database
  migrations, whether email is configured, account and administrator counts,
  the registration mode, and backup guidance.
- **People**: every account with its email, sign-in methods, confirmation,
  lockout, and two-step status. Search by name or email, and make or remove
  administrators. The server always keeps at least one administrator.
- **Registration**: choose who can create accounts (see below).
- **Email**: the SMTP host, port, and sender, plus **Send test email**, which
  sends one message to your own confirmed address (at most once every 30
  seconds).

### Who is an administrator

An account is an administrator when either is true:

1. **It was the first account.** On a new, empty server, the first account to
   register (with a password or an external provider) becomes the
   administrator. Two simultaneous first sign-ups promote neither; use the
   configuration below instead.
2. **The configuration names it.** List confirmed email addresses in
   `OpenWishSettings__Administrators__N`:

   ```bash
   OpenWishSettings__Administrators__0=you@example.com
   OpenWishSettings__Administrators__1=partner@example.com
   ```

   The address must belong to an account whose email is confirmed. These
   administrators can't be removed in the console; remove them from the
   configuration and restart.

Administrators can make any account with a confirmed email an administrator
from **People**. Changes apply on the next page load, without signing in again.

**Upgrading an existing server:** upgrades never promote anyone
automatically, because the first account on an older server may not be the
operator. Add your own address to `OpenWishSettings__Administrators__0`,
restart, and open **Administration**. From there you can make other people
administrators. To move your own access out of the configuration, have
another administrator grant it in the console, then remove the setting.

### Registration modes

| Mode | Who can create an account |
|------|---------------------------|
| **Open** (default) | Anyone who can reach the server. This is how earlier versions behaved. |
| **Invite-only** | Only addresses with a pending friend invitation, or with an event invitation that hasn't been declined (including guests who joined without an account). They must register with the invited address and confirm it. |
| **Closed** | No one, except the first account on a brand-new server. |

In every mode:

- Existing accounts sign in normally, with a password or a linked provider.
- Invited guests can join events without an account through their private
  invitation link.
- Friend join codes and QR codes connect existing accounts; they don't count
  as invitations for invite-only registration.

In invite-only mode, a sign-up from an address without an invitation shows the
same "check your email" page as a successful one, so the form can't reveal who
has been invited. If that address has no account, OpenWish emails it to
explain that it needs an invitation. New external-provider sign-ups without
an invitation return to the sign-in page with an explanation. When
registration is closed, sign-up links are hidden and the registration page
explains that the server isn't accepting new accounts.

The mode is stored in the database (`InstanceSettings`), so it survives
restarts and applies to every replica.

## Environment Configuration

All OpenWish configuration uses environment variables. This section documents the available settings.

### Required Configuration

| Variable | Default | Description |
|----------|---------|-------------|
| `ConnectionStrings__OpenWish` | (none) | PostgreSQL connection string. Format: `Server=HOST;Port=PORT;Database=DB;User Id=USER;Password=PASS` |
| `OpenWishSettings__OwnDatabaseUpgrades` | `false` | If `true`, automatically applies pending migrations on startup. Recommended: `true` for Docker deployments |

### Optional Configuration

Set `OpenWishSettings__DefaultCurrency` to a three-letter ISO 4217 currency code
such as `UAH` or `EUR`. It defaults to `USD` and applies to newly priced items and
budgets. Changing the setting keeps the currency of saved amounts. Upgrading
records prices and budgets from older versions as USD.

#### Administrators

`OpenWishSettings__Administrators__0`, `__1`, and so on name the confirmed
email addresses that are always administrators. See
[Who is an administrator](#who-is-an-administrator).

#### Email (SMTP)

Configure email for password reset and account confirmation (required for first account registration):

```bash
OpenWishSettings__EmailConfig__SmtpHost=smtp.gmail.com
OpenWishSettings__EmailConfig__SmtpPort=587
OpenWishSettings__EmailConfig__SmtpUser=your-email@gmail.com
OpenWishSettings__EmailConfig__SmtpPass=your-app-password
OpenWishSettings__EmailConfig__SmtpFrom=noreply@yourdomain.com
```

Confirmation, email change, and password reset emails are limited per hour.
Each address gets at most 3, each network address (or IPv6 /64) can trigger
`HourlyLimitPerSource` (default 5), and the whole server sends at most
`HourlyLimit` (default 200). A request over a limit is refused with a
"try again later" message rather than queued, and reaching the server limit
logs a warning. Raise the limits if many people sign up from one network at
once:

```bash
OpenWishSettings__AccountEmails__HourlyLimit=200
OpenWishSettings__AccountEmails__HourlyLimitPerSource=5
```

**Important**: 
- **SMTP is required for first account registration**. The confirmation email is sent before account activation is complete.
- Use application-specific passwords, not your Gmail password. See [Gmail App Passwords](https://myaccount.google.com/apppasswords).

#### Google Sign-In (OAuth)

To enable Google sign-in:

1. **Create a Google OAuth application** at [Google Cloud Console](https://console.cloud.google.com/):
   - Create a new project
   - Create an OAuth 2.0 credential (Web application)
   - Add authorized redirect URIs: `https://yourdomain.com/signin-google`

2. **Configure environment variables**:
   ```bash
   Authentication__Google__ClientId=your-client-id.apps.googleusercontent.com
   Authentication__Google__ClientSecret=your-client-secret
   ```

#### Connected apps

Let other apps you run add gift ideas for the people who connect them. Each
app needs a client ID, a secret of at least 32 characters, and its exact
callback URL:

```bash
OpenWishSettings__BaseUri=https://yourdomain.com/
OpenWishSettings__Integrations__Apps__0__ClientId=studio
OpenWishSettings__Integrations__Apps__0__ClientSecret=generate-with-openssl-rand-base64-48
OpenWishSettings__Integrations__Apps__0__DisplayName=Studio Notebook
OpenWishSettings__Integrations__Apps__0__RedirectUris__0=https://studio.yourdomain.com/api/integrations/openwish/callback
```

People then connect from inside the app and manage access under **Account
settings > Connected apps**. Without any registered app, the feature stays
hidden. See [Connected apps](INTEGRATIONS.md) for every setting, the privacy
guarantees, and the API the app uses.

#### TLS/SSL Certificate

For HTTPS in production:

```bash
# Option 1: Self-signed certificate (development only)
# See [SELF_SIGNED_CERTIFICATE.md](SELF_SIGNED_CERTIFICATE.md)

# Option 2: Use a reverse proxy (recommended)
# Place nginx, Caddy, or Traefik in front of OpenWish
# They handle TLS termination and forwarded-header trust:
ForwardedHeaders__KnownProxies=reverse-proxy
# or for networks:
ForwardedHeaders__KnownNetworks=10.0.0.0/8
```

#### Logging

Control application logging verbosity:

```bash
Logging__LogLevel__Default=Information
Logging__LogLevel__OpenWish=Information
Logging__LogLevel__Microsoft=Warning
```

Valid levels: `Trace`, `Debug`, `Information`, `Warning`, `Error`, `Critical`

## Database Management

### Connection Strings

**Local development**:
```
Server=localhost;Port=5432;Database=OpenWish;User Id=openwish;Password=YourPassword
```

**Docker Compose (same network)**:
```
Server=database;Port=5432;Database=OpenWish;User Id=openwish;Password=YourPassword
```

**Remote server**:
```
Server=db.example.com;Port=5432;Database=OpenWish;User Id=openwish;Password=YourPassword;SSL Mode=Require
```

### Backup Strategy

Back up two things: the PostgreSQL database, which holds every account, list,
event, and setting, and the Data Protection key volume (`/key-ring` in the
Compose example), which keeps people signed in and two-step verification
working after a restore. **Administration > Server health** links here.

> Members can also copy their own lists out of OpenWish without operator help:
> **Account > Personal data > Download my wishlists** saves a JSON file that the
> same page can import as new private lists. This is a convenience for people,
> not a replacement for database backups; it excludes friends, events,
> reservations, and comments.

#### Regular Backups with pg_dump

1. **Create a backup script** (`backup-openwish.sh`):
   ```bash
   #!/bin/bash
   BACKUP_DIR="/var/backups/openwish"
   DATE=$(date +%Y%m%d_%H%M%S)
   
   mkdir -p $BACKUP_DIR
   docker run --rm --volumes-from openwish-postgres \
     -v $BACKUP_DIR:/backup \
     postgres:18 \
     pg_dump -U openwish OpenWish | gzip > $BACKUP_DIR/openwish_$DATE.sql.gz
   
   # Keep last 30 days of backups
   find $BACKUP_DIR -name "openwish_*.sql.gz" -mtime +30 -delete
   ```

2. **Schedule daily backups** with cron:
   ```bash
   0 2 * * * /path/to/backup-openwish.sh
   ```

#### Volume Backups

For complete system backups including database files:

```bash
docker-compose stop
tar -czf openwish-backup-$(date +%Y%m%d).tar.gz openwish-data/
docker-compose start
```

#### Restore from Backup

```bash
# Drop and recreate database
docker exec openwish-postgres dropdb -U openwish OpenWish
docker exec openwish-postgres createdb -U openwish OpenWish

# Restore from backup
zcat backup-file.sql.gz | docker exec -i openwish-postgres psql -U openwish OpenWish
```

### Database Maintenance

Monitor and maintain database health:

```bash
# Connect to PostgreSQL
docker exec -it openwish-postgres psql -U openwish OpenWish

# Useful queries:
# - Check database size:
SELECT pg_database.datname, 
       pg_size_pretty(pg_database_size(pg_database.datname)) 
FROM pg_database 
WHERE datname = 'OpenWish';

# - List active connections:
SELECT * FROM pg_stat_activity WHERE datname = 'OpenWish';

# - Run maintenance:
VACUUM ANALYZE;
```

## SSL/TLS Configuration

### Option 1: Self-Signed Certificate (Development)

See [SELF_SIGNED_CERTIFICATE.md](SELF_SIGNED_CERTIFICATE.md) for detailed instructions.

### Option 2: Reverse Proxy with Let's Encrypt (Recommended)

Use Caddy or nginx to handle TLS termination:

**Caddy example**:
```bash
# Install Caddy and create Caddyfile
caddy reverse-proxy --from https://openwish.example.com --to http://localhost:5001
```

Caddy automatically obtains and renews Let's Encrypt certificates.

### Option 3: Docker Reverse Proxy

Add a reverse proxy service to `docker-compose.yml`:

```yaml
reverse-proxy:
  image: caddy:latest
  container_name: openwish-caddy
  environment:
    DOMAIN: openwish.example.com
  volumes:
    - ./Caddyfile:/etc/caddy/Caddyfile
    - caddy-data:/data
    - caddy-config:/config
  ports:
    - "80:80"
    - "443:443"
  depends_on:
    - web
  restart: unless-stopped

volumes:
  caddy-data:
  caddy-config:
```

## Monitoring and Logging

### Container Logs

View application logs:

```bash
# Recent logs
docker-compose logs web

# Follow logs in real-time
docker-compose logs -f web

# Last 100 lines
docker-compose logs --tail=100 web

# Timestamp with logs
docker-compose logs --timestamps web
```

### Health Checks

OpenWish includes a health check endpoint (Development environments only):

```bash
curl http://localhost:5001/health
```

Expected response: HTTP 200 OK

**Note**: For production deployments in Development mode, enable with:
```bash
ASPNETCORE_ENVIRONMENT=Development
```

### Metrics and Performance

Monitor resource usage:

```bash
# Container stats
docker stats openwish-web openwish-postgres

# Database connections
docker exec openwish-postgres psql -U openwish -d OpenWish \
  -c "SELECT count(*) FROM pg_stat_activity;"
```

## Common Troubleshooting

### Application Won't Start

**Issue**: Container exits immediately

**Solution**:
```bash
docker-compose logs web
# Check for database connection errors
# Verify ConnectionStrings__OpenWish is correct
```

### Database Connection Refused

**Issue**: "could not connect to database"

**Solution**:
```bash
# Verify database is running
docker-compose ps
docker-compose logs database

# Check connection string
docker exec openwish-web env | grep ConnectionStrings
```

### Slow Performance

**Issue**: Application is sluggish or unresponsive

**Solution**:
```bash
# Check resource usage
docker stats
# Consider increasing container memory/CPU limits

# Run database vacuum
docker exec openwish-postgres vacuumdb -U openwish OpenWish

# Check for long-running queries
docker exec openwish-postgres psql -U openwish -d OpenWish \
  -c "SELECT now() - query_start, query FROM pg_stat_activity WHERE state = 'active';"
```

### Email Not Sending

**Issue**: Password resets or notifications not arriving

**Solution**:
```bash
# Verify SMTP configuration
docker exec openwish-web env | grep SmtpHost
# Check application logs for SMTP errors
docker-compose logs web | grep -i smtp

# Test SMTP connection
docker exec openwish-postgres telnet smtp.gmail.com 587
```

Administrators can also send a test message from **Administration > Email**.
It reports whether the mail server accepted the message.

### Users Unable to Log In

**Issue**: Login fails with "Invalid credentials"

**Solution**:
```bash
# Check user table
docker exec openwish-postgres psql -U openwish -d OpenWish \
  -c "SELECT Id, UserName, NormalizedUserName FROM AspNetUsers LIMIT 10;"

# Reset a user password (requires admin intervention)
# Delete the user and have them re-register
```

## Security Considerations

1. **Use strong passwords** for both PostgreSQL and email accounts
2. **Enable HTTPS** in production using a reverse proxy
3. **Restrict network access** to the database port (5432) to local containers only
4. **Keep OpenWish updated** to receive security patches
5. **Use application-specific passwords** for Google OAuth and email, not personal passwords
6. **Regularly backup** your database and store backups securely
7. **Monitor logs** for suspicious activity

## Performance Optimization

For groups with many wishlists, events, or users:

### Database Optimization

Pass PostgreSQL server settings directly to the `postgres` command:

```yaml
database:
  command:
    - postgres
    - -c
    - shared_buffers=256MB
    - -c
    - effective_cache_size=1GB
```

### Container Resources

```yaml
web:
  deploy:
    resources:
      limits:
        cpus: '2'
        memory: 2G
      reservations:
        cpus: '1'
        memory: 1G
```

### Network Optimization

- Place the database and web container on the same Docker network
- Consider adding a local cache layer if product metadata import is slow

## Migration from Other Platforms

If you're migrating from another wishlist platform:

1. **Export data** from the old platform (CSV format if available)
2. **Create wishlists** in OpenWish and manually import items or
3. **Contact support** for custom migration assistance

OpenWish does not currently support automated imports from other platforms.

## Getting Help

- **Documentation**: Review [DEVELOPING.md](../DEVELOPING.md) for development setup
- **GitHub Issues**: Report bugs at [mitch-b/OpenWish](https://github.com/mitch-b/OpenWish/issues)
- **Docker Hub**: [OpenWish container](https://github.com/mitch-b/OpenWish/pkgs/container/openwish-web)

## Version History

See [releases.json](../src/OpenWish.Web/wwwroot/releases.json) for release notes and version history.
