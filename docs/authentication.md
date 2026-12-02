# Authentication

**Every endpoint requires a login.** A fallback policy requires an authenticated user wherever an endpoint doesn't say otherwise, so new features are protected without doing anything. A request without a valid token gets 401, and a logged-in user without the required role gets 403, both as ProblemDetails.

<!--#if (identity)-->
**A login is not authorization.** Anyone can create an account at `/account/register`, so with only the fallback policy a stranger can register and then call every endpoint, deletes included. Before going live, decide what each endpoint needs beyond a login, such as a role (see *Roles*).

<!--#elseif (keycloak)-->
**A login is not authorization.** The realm's registration is open (Keycloak's login page has a *Register* link), so with only the fallback policy a stranger can register and then call every endpoint, deletes included. Before going live, decide what each endpoint needs beyond a login, such as a role (see *Roles*), or turn registration off in the realm.

<!--#endif-->
Only the health checks (`/health`, `/alive`, Development only) and the OpenAPI document allow anonymous access. To open an endpoint of your own, add `.AllowAnonymous()` in its `Register`:

```csharp
app.MapGet("/status", Handler).AllowAnonymous();
```

The shared code is in `Api/Configuration/Authentication/`; each provider adds its own folder there.

## Who is calling

`ICurrentUser` (`Infrastructure/CurrentUser/`) tells the code who made the request:

<!--#if (entra)-->
- `UserId` is the login's ID: the standard name identifier claim, which holds the user's object ID (`oid`) in the tenant. Entra's subject (`sub`) is different for every app, so it isn't used. It is `null` without a login, and outside a request (background work such as the outbox).
<!--#elseif (identity)-->
- `UserId` is the login's ID: the standard name identifier claim, which holds the account's ID in `AspNetUsers`. It is `null` without a login, and outside a request (background work such as the outbox).
<!--#else-->
- `UserId` is the login's ID: the standard name identifier claim, which the token's subject (`sub`) fills. It is `null` without a login, and outside a request (background work such as the outbox).
<!--#endif-->
- `IsAuthenticated` is `true` for a logged-in user.

Options that work per user read it, so they need no change: idempotency keys, for example, belong to the user who sent them.

The login ID is not the ID of an entity in your database. To link your own user records to logins, store the login ID on them (a `LoginId` column) and look it up with `ICurrentUser.UserId`.

## Roles

The provider's roles become standard role claims, so the usual ASP.NET Core checks work:

```csharp
app.MapDelete("/users/{id:guid}", Handler)
	.RequireAuthorization(policy => policy.RequireRole("admin"));
```

For a rule used on several endpoints, name a policy once and use the name:

```csharp
builder.Services.AddAuthorizationBuilder()
	.AddPolicy("Admins", policy => policy.RequireRole("admin"));

app.MapDelete("/users/{id:guid}", Handler).RequireAuthorization("Admins");
```

Checks about a specific record ("only the task's owner can edit it") belong in the handler: load the record, compare its owner with `ICurrentUser.UserId`, and return 403 (or 404, to hide that it exists).

## Several ways to sign in

Signing up with an email, a Google account or a Microsoft account in the same app is the identity provider's job, not the API's: the provider offers the sign-in methods (federation) and always issues the same kind of token, so the API keeps trusting one issuer and doesn't change.

<!--#if (keycloak)-->
Keycloak does this: registration with an email is on in the realm, and Google, Microsoft and other providers are added to the realm. See *Registration and social logins* below.
<!--#elseif (entra)-->
This option works with a workforce tenant: your organization's accounts. For customers who sign up with an email, Google or Microsoft, Microsoft's product is **Entra External ID** (a customer tenant). Its tokens work the same way, but it has its own login domain (`ciamlogin.com`) and issuer, which this option doesn't set up yet.
<!--#elseif (identity)-->
With ASP.NET Core Identity, accounts are email and password only. Identity supports external logins (`AddGoogle`, `AddMicrosoftAccount`) only through cookies and redirects, for server-rendered apps; the token endpoints of `MapIdentityApi` don't. For email, Google and Microsoft together, use Keycloak or a hosted provider instead (see *Switching providers*).
<!--#endif-->

## Switching providers

The providers are alternatives: a solution has one. Adding another with the CLI (`add keycloak`, `add entra`, `add identity`) replaces the current one in the code, and leaves the rest to you:

- **User IDs change.** `ICurrentUser.UserId` is the new provider's ID for the user, so anything stored under the old ID (a `LoginId` on your own records) no longer matches.
- **Accounts don't move.** Users stay in the old provider; moving them is a migration of its own (Keycloak and Entra ID can import users).
- **Settings stay behind**, such as the Entra tenant and client IDs in the AppHost's user secrets. They are harmless; remove them if you like.
- **Identity's tables.** Moving away from Identity, `AppDbContext` stops inheriting `IdentityDbContext`, so the next `dotnet ef migrations add` drops the `AspNetUsers` tables and the accounts in them: read that migration before applying it. Moving to Identity, create the migration the CLI prints.

<!--#if (keycloak)-->
## Keycloak

The API validates the access tokens Keycloak issues (JWT bearer, `Microsoft.AspNetCore.Authentication.JwtBearer`). Keycloak is Apache 2.0.

### Running it locally

The AppHost runs Keycloak in a container (`quay.io/keycloak/keycloak`) at **`http://localhost:18080`**, a fixed port so the API, the `.http` file and your tools know where it is. It imports the realm in `aspire/CleanSlices.AppHost/Keycloak/realm.json` on every start:

| What | Value |
|---|---|
| Realm | `cleanslices-realm` |
| Client | `cleanslices-api`: public, authorization code with PKCE, and the password grant for tests and the `.http` file |
| Role | `admin` |
| Test users | `user` / `user`, and `admin` / `admin` with the `admin` role |
| Registration | open, with the email as username; Google and Microsoft can be added (see below) |
| Access tokens | valid for one hour |

Nothing else is kept: users and changes made in the admin console are gone after a restart. Change the realm file instead, or export the realm from the admin console and replace the file.

The admin console is at `http://localhost:18080/admin`, as the user `admin` of the *master* realm (a different user from the realm's `admin`). Its password is generated on the first run and kept in the AppHost's user secrets:

```
dotnet user-secrets list --project aspire/CleanSlices.AppHost
```

Look for `Parameters:cleanslices-keycloak-password`.

### Getting a token

The first request in `src/CleanSlices.Api/CleanSlices.Api.http` logs in the test user; the other requests send its token. From a shell:

```
curl -s -d "grant_type=password&client_id=cleanslices-api&username=user&password=user" \
  http://localhost:18080/realms/cleanslices-realm/protocol/openid-connect/token
```

The OpenAPI document describes the login (OAuth2, authorization code), so API reference pages can sign in through Keycloak.

### Registration and social logins

**Registration** is open: Keycloak's login page has a *Register* link, and the email is the username. The page is part of the browser login (authorization code), so the password grant of the tests and the `.http` file never shows it. The realm sends no email until you set up SMTP (*Realm settings › Email*), so email verification and *Forgot password* stay off; turn them on under *Realm settings › Login* once it does.

**Google, Microsoft and others** are identity providers of the realm. Each needs an app registered with that provider:

1. **Google**: in the Google Cloud console (*APIs & Services › Credentials*), create an OAuth client ID of type *Web application*, with the redirect URI `http://localhost:18080/realms/cleanslices-realm/broker/google/endpoint`.
2. **Microsoft**: in the Entra admin center, register an application for *accounts in any organizational directory and personal Microsoft accounts*, with the redirect URI `http://localhost:18080/realms/cleanslices-realm/broker/microsoft/endpoint`, and create a client secret.
3. In the admin console, *Identity providers › Google* (or *Microsoft*): paste the client ID and secret.

The login page then shows a button for each. The first sign-in creates a Keycloak user, or offers to link it to an existing one with the same email, so one person stays one user. The API sees an ordinary Keycloak token: the same `sub` for that user every time, and the realm's roles.

The realm is imported again on every start and nothing else is kept, so a provider added in the admin console is gone after a restart. Add it to `realm.json` instead, without committing its secret: Keycloak reads `${vault.<key>}` from a vault.

```json
"identityProviders": [
  {
    "alias": "google",
    "providerId": "google",
    "enabled": true,
    "trustEmail": true,
    "config": { "clientId": "<client-id>", "clientSecret": "${vault.google-secret}" }
  }
]
```

With a file vault, the container gets `KC_VAULT=file` and `KC_VAULT_DIR` (a bind mount in the AppHost, like the realm's), and each secret is a file named `<realm>_<key>` (here `cleanslices-realm_google-secret`), kept out of git.

### Settings

The AppHost passes the authority of its Keycloak to the API (`http://localhost:18080/realms/cleanslices-realm`), so local runs need no settings:

| Setting | Default | |
|---|---|---|
| `Authentication:Keycloak:Authority` | none: required | The realm's URL; tokens must have been issued by it |
| `Authentication:Keycloak:Audience` | `cleanslices-api` | Tokens must name it in `aud`; the realm's client adds it with an audience mapper |

The API doesn't start without the authority, and outside Development the authority must use HTTPS. `User.Identity.Name` is the token's `preferred_username` (the username, or the email for users who registered).

**With your own Keycloak**, set the authority to your realm, and make sure its access tokens carry the audience: add an *Audience* mapper to the client (or a client scope) that includes `cleanslices-api`. Realm roles come from the token's `realm_access.roles`, which the default `roles` client scope adds. Client roles (`resource_access`) aren't read; map them as realm roles, or read them the same way in `KeycloakAuthentication`.

### Production notes

- The password grant is enabled on the realm's client only for tests and local requests; turn it off (`directAccessGrantsEnabled`) in a real realm. Browser apps use the authorization code flow with PKCE.
- `start-dev` keeps its data in a file database inside the container (`dev-file`), lost when the container is recreated, and serves HTTP. A real Keycloak runs with `start`, its own database and HTTPS.
<!--#elseif (entra)-->
## Microsoft Entra ID

The API validates the access tokens Entra ID issues for your app registration (JWT bearer, `Microsoft.AspNetCore.Authentication.JwtBearer`). Entra ID is an Azure service: you need a tenant (the free tier is enough for development). There is nothing to run locally.

### Registering the API

In the Entra admin center (*Identity › Applications › App registrations*), or with `az ad app create`:

1. **Register an application** for the API, single tenant. Its *Application (client) ID* and *Directory (tenant) ID* are the two settings below.
2. **Expose an API**: set the Application ID URI (`api://<client-id>` by default; if you choose another, set `AppIdUri` below) and add a scope named `access_as_user`.
3. **App roles**: add a role with the value `admin` (allowed member types: users), then assign it to users under *Enterprise applications › your app › Users and groups*. Assigning it to groups needs Entra ID P1. Assigned roles arrive in the token's `roles` claim and become role claims.
4. For a client that signs users in (a browser app), register it, add the `access_as_user` scope under its *API permissions*, and let it sign users in with the authorization code flow and PKCE. API reference pages are the exception: the OpenAPI document names the API's own client ID (`x-scalar-client-id`), so a page signs in with the API's registration once that registration has a *Single-page application* platform with the page's address as redirect URI.
5. Optionally, under *Enterprise applications › your app › Properties*, set **Assignment required?** to *Yes*: Entra then issues tokens for the API only to the users and apps assigned to it.

### Scopes and app roles

Any app in the tenant can ask Entra for a token for your API, so a valid signature, issuer and audience aren't enough. The API accepts a token only if it has one of:

- **the `access_as_user` scope** in `scp`: a *delegated* token, for a user signed in through a client that was granted the scope;
- **an app role** in `roles`: a role assigned to the user, or an *application permission* granted to an app that calls with its own identity (client credentials, no user).

Anything else gets 401, as does a token without an object ID (`oid`). The roles of users and apps share one claim: an app role whose allowed member types include *Applications* can be granted to apps, and then `RequireRole("admin")` lets that app through as well. Keep the roles meant for people as *Users* only. An app's token has `idtyp` = `app`, if an endpoint needs to tell them apart.

### Settings

| Setting | Default | |
|---|---|---|
| `Authentication:Entra:TenantId` | – (required) | The directory (tenant) ID |
| `Authentication:Entra:ClientId` | – (required) | The API's application (client) ID |
| `Authentication:Entra:Instance` | `https://login.microsoftonline.com/` | The login URL; only the public cloud is supported (v1 tokens must come from `sts.windows.net`) |
| `Authentication:Entra:Scope` | `access_as_user` | The scope a user's token must have, and the one the OpenAPI document asks for |
| `Authentication:Entra:AppIdUri` | `api://<client-id>` | The Application ID URI, if you set another one |

The API refuses to start without the tenant and client IDs. With the AppHost you don't set them on the API: on the first run the dashboard asks for the parameters `cleanslices-entra-tenant-id` and `cleanslices-entra-client-id`, keeps them in the AppHost's user secrets, and passes them to the API. Without the AppHost, put them in the API's user secrets or environment (`Authentication__Entra__TenantId`, ...).

Tokens are accepted when Entra issued them for the tenant, in either version (v1 tokens come from `https://sts.windows.net/<tenant-id>/`, v2 from `…/<tenant-id>/v2.0`, depending on the registration's *accessTokenAcceptedVersion*), and when their audience is the client ID or the Application ID URI.

### Getting a token

The quickest way is the Azure CLI. Allow it once: under *Expose an API › Authorized client applications*, add the Azure CLI's client ID, `04b07795-8ddb-461a-bbee-02f9e1bf7b46`, with the `access_as_user` scope. Then:

```
az login --tenant <tenant-id>
az account get-access-token --scope api://<client-id>/access_as_user --query accessToken -o tsv
```

Paste the token into `@token` at the top of `src/CleanSlices.Api/CleanSlices.Api.http`; it lasts about an hour. The OpenAPI document describes the login (OAuth2, authorization code against your tenant), so API reference pages can sign in with Entra.

### Beyond this option

The option only validates tokens, for one tenant. For calling other APIs on the user's behalf (Microsoft Graph, your own services) or for accepting several tenants, use `Microsoft.Identity.Web` (`AddMicrosoftIdentityWebApi`) instead: it adds token acquisition and multi-tenant issuer checks, at the cost of more dependencies.
<!--#elseif (identity)-->
## ASP.NET Core Identity

The API keeps its own login accounts with ASP.NET Core Identity, in the same database as your data: `AppDbContext` inherits `IdentityDbContext<AppUser>`, so Identity's tables (`AspNetUsers`, `AspNetRoles`, …) come with your migrations. Create one after adding the option:

```
dotnet ef migrations add AddIdentity --project src/CleanSlices.Infrastructure
```

`AppUser` (`Infrastructure/Identity/`) is the login account, not a domain entity; add profile fields to it if you need them. Its ID is Identity's string key, which is what `ICurrentUser.UserId` returns.
<!--#if (samples)-->

The sample's `AppDbContext.Users` are the domain's users, not the logins: it hides `IdentityDbContext.Users`. The accounts are `Set<AppUser>()`, in `AspNetUsers`.
<!--#endif-->

### Endpoints

`MapIdentityApi` adds the account endpoints under **`/account`**:

| Endpoint | Login | |
|---|---|---|
| `POST /account/register` | no | `{ email, password }` creates an account |
| `POST /account/login` | no | `{ email, password }` returns `accessToken` (valid for one hour) and `refreshToken` |
| `POST /account/refresh` | no | `{ refreshToken }` returns new tokens |
| `confirmEmail`, `resendConfirmationEmail`, `forgotPassword`, `resetPassword` | no | the email flows |
| `/account/manage/info`, `/account/manage/2fa` | yes | the logged-in user's account |

Send the access token as `Authorization: Bearer <token>`. The tokens are Identity's own format, not JWTs: only this API can read them. The `.http` file registers a user, logs in and sends the token.

**Bearer tokens only.** Microsoft's default for browser apps on the same site is Identity's cookies; this option uses tokens instead, because they work for any client (mobile, other services, another domain) and need no CSRF protection. A login with `useCookies=true` or `useSessionCookies=true` gets 400 (`Account.CookiesNotSupported`). The tokens can't be revoked: after a password change the refresh token stops working, but an access token already issued stays valid until it expires (one hour). Shorten that with `BearerTokenOptions.BearerTokenExpiration` if it matters.

**Passwords** need at least eight characters, with an upper-case letter, a lower-case letter, a digit and a symbol. After five failed logins an account is locked for five minutes.

### Registration

Registration is open to anyone (see the top of this page). Two things to know before going live:

- **It tells whether an email has an account.** Registering a taken email gets 400 (`This email is already in use.`), and only existing accounts get locked out (`LockedOut` instead of `Failed`). This is Identity's behavior. The usual fix is to require a confirmed email: registration then always succeeds, and the email says whether an account already existed. That needs an `IEmailSender<AppUser>` (see *Production notes*).
- **Nothing limits the attempts** beyond the lockout. Add a rate limit to `/account` (`AddRateLimiter`, then `.RequireRateLimiting(...)` on the group in `IdentityAuthentication`).

### Errors

The `/account` endpoints are Identity's, and their errors don't follow [error-handling.md](error-handling.md): `errors` is keyed by Identity's codes (`passwordTooShort`, `duplicateUserName`, `invalidEmail`), not by JSON fields, and the title is `One or more validation errors occurred.`. A failed login is 401 with `detail` `Failed` or `LockedOut`. The responses are still ProblemDetails, with `requestId` and `traceId`.

### Roles

The `admin` role is seeded (`AppRoles.Admin`, in the model, so it comes with the migration). There are no endpoints that assign roles.

**The first admin** registers like anyone else; then the API's `make-admin` command gives the account the role and exits without starting the API:

```
dotnet run --project src/CleanSlices.Api -- make-admin you@example.com
```

It needs the API's database settings. Deployed, run it next to the app (`dotnet CleanSlices.Api.dll make-admin you@example.com`). Locally, the AppHost passes the connection string only to the running API, so add it yourself, copied from the database resource in the Aspire dashboard: `... make-admin you@example.com --ConnectionStrings:Database "<connection string>"`. There is deliberately no setting that promotes an email when it registers: registration is open, so whoever registered that email first would become the admin.

From your own code, give a user a role with `UserManager`:

```csharp
var user = await users.FindByEmailAsync(email);
await users.AddToRoleAsync(user!, AppRoles.Admin);
```

Roles are written into the token when the user logs in, so a new role shows up at the next login (or refresh).

### Production notes

- **Emails aren't sent.** Identity's email flows (confirmation, password reset) call `IEmailSender<AppUser>`, which does nothing by default. Register your own implementation to send them; until then, accounts don't need a confirmed email.
- **Share the Data Protection keys.** The tokens are encrypted with ASP.NET Core Data Protection. With several instances, or across restarts in a container, every instance must use the same keys, or tokens from one won't work on another: persist them (`AddDataProtection().PersistKeysTo…`, for example to Redis, a database or Azure Blob Storage).
- Lockout, 2FA and the password rules are configured in `AddIdentityCore<AppUser>(options => …)`, in `IdentityAuthentication`.
<!--#endif-->

## Tests

The tests log in for you: `ApiFactory` gets a token for the test user once per run and adds it to every client it creates, so endpoint tests need nothing extra. For another user, call `factory.LoginAsync(TestUsers.Admin)` and set the `Authorization` header yourself. To check that an endpoint requires a login, remove the header:

```csharp
var client = factory.CreateClient();
client.DefaultRequestHeaders.Authorization = null;
```

<!--#if (keycloak)-->
The tests run Keycloak in a container (Testcontainers) with the same realm file as the AppHost.
<!--#elseif (entra)-->
The tests don't call Entra ID: the test factory signs its own tokens and the API trusts only that key. Everything else is the real validation (issuer, audience, the scope or app role, roles, the object ID as the user ID); only fetching Entra's signing keys isn't tested.
<!--#elseif (identity)-->
The test users register and log in through `/account/register` and `/account/login`; the admin gets its role through the `make-admin` command's code (`MakeAdminAsync`). The test hosts share their Data Protection keys, so a token works on every host a test starts.
<!--#endif-->
