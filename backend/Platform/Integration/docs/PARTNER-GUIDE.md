# Sending events to Company and asking us: partner guide

This guide is for partners who send events (webhooks) to Company's Integration Gateway or ask it questions (queries).
It covers the address, the headers, how to sign a request, what each answer means and when to retry. Sections 2–6 are
about events, section 7 about queries; both use the same key and the same signing. The design behind it is
docs/plans/INTEGRATION-PLAN.md §9 (D12–D15).

## 1. What you get from us

| Item | Example | Notes |
|---|---|---|
| Base URL | `https://partners.example.com` | HTTPS only. Plain HTTP is redirected and must not be used. |
| Partner id | `acme` | Who you are to us. You never send it: the key says it. |
| Key id | `pk-3f9c0a1b2c3d4e5f60718293` | Public. Sent in every request. |
| Secret | `Zm9vYmFyLi4u...` | Shown **once** when the key is created. Keep it in a secret store; never log it or send it. |
| Allowed events | `party-verification.revoked` | Other event types are refused. |
| Allowed queries | `customer-status` | Other queries are refused (403). |
| IP allow-list (optional) | `203.0.113.0/24` | When set, only these addresses may call. |
| Rate limit | 600 requests per minute | Per partner, events and queries together. Above it you get 429. |

A partner can have **two active keys** at a time, so you can rotate without downtime: we create the new key, you switch
to it, we revoke the old one. A revoked or expired key stops working at once (within seconds on every Gateway pod).

## 2. The request

```
POST /partners/v1/events/{eventType}
Content-Type: application/json
X-Partner-Key: <key id>
X-Partner-Timestamp: <Unix time in seconds, e.g. 1765526400>
X-Partner-Event-Id: <your unique id of this event, at most 200 characters>
X-Partner-Signature: sha256=<lowercase hex HMAC-SHA256>

<body: UTF-8 JSON, at most 256 KB>
```

- `{eventType}` is the event's name, for example `party-verification.revoked`.
- `X-Partner-Event-Id` must be unique per event on your side and **the same when you resend that event**. We keep the
  first copy and answer every resend with the same receipt, so retrying is always safe.
- `X-Partner-Timestamp` is the time you sign the request. We accept it up to **5 minutes** before or after our clock;
  keep your clock synchronised (NTP).

### Event `party-verification.revoked`

A tax number you registered for a party is no longer valid. Every Company customer with that number is marked
"Revoked".

```json
{ "taxNumber": "300123456700003", "reason": "deregistered", "occurredAt": "2026-12-12T08:00:00Z" }
```

| Field | Required | Rules |
|---|---|---|
| `taxNumber` | yes | 3–30 letters, digits or `-` (spaces are removed, letters upper-cased). |
| `reason` | no | Free text, at most 200 characters. Default `revoked`. |
| `occurredAt` | no | ISO 8601 time. Default: when we received it. |

## 3. Signing

The signature proves the request comes from you and was not changed on the way.

1. Take the timestamp you put in `X-Partner-Timestamp`, exactly as sent (for example `1765526400`).
2. Take the raw body bytes, exactly as sent (no re-formatting after signing).
3. Build the message: `timestamp + "." + body`.
4. Compute HMAC-SHA256 of the message with your secret (the secret's UTF-8 bytes are the HMAC key).
5. Send `X-Partner-Signature: sha256=` followed by the 64 lowercase hex characters of the result.

We compare signatures in constant time. Any change to the body, the timestamp or the secret gives a different
signature.

### curl (bash)

```bash
KEY_ID='pk-3f9c0a1b2c3d4e5f60718293'
SECRET='<your secret>'
BODY='{"taxNumber":"300123456700003","reason":"deregistered"}'
TS=$(date +%s)
SIG=$(printf '%s.%s' "$TS" "$BODY" | openssl dgst -sha256 -hmac "$SECRET" -hex | sed 's/^.*= //')

curl -sS -X POST "https://partners.example.com/partners/v1/events/party-verification.revoked" \
  -H 'Content-Type: application/json' \
  -H "X-Partner-Key: $KEY_ID" \
  -H "X-Partner-Timestamp: $TS" \
  -H "X-Partner-Event-Id: evt-2026-000123" \
  -H "X-Partner-Signature: sha256=$SIG" \
  --data-binary "$BODY"
```

Use `--data-binary` (not `-d`), so curl sends the body exactly as signed.

### C#

```csharp
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

static async Task<HttpResponseMessage> SendAsync(HttpClient http, string keyId, string secret, string eventType, string eventId, string json)
{
    var body = Encoding.UTF8.GetBytes(json);
    var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
    var message = Encoding.UTF8.GetBytes(timestamp + ".").Concat(body).ToArray();
    var signature = "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), message));

    using var request = new HttpRequestMessage(HttpMethod.Post, $"/partners/v1/events/{eventType}")
    {
        Content = new ByteArrayContent(body) { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } },
    };
    request.Headers.Add("X-Partner-Key", keyId);
    request.Headers.Add("X-Partner-Timestamp", timestamp);
    request.Headers.Add("X-Partner-Event-Id", eventId);
    request.Headers.Add("X-Partner-Signature", signature);
    return await http.SendAsync(request);
}
```

## 4. Answers

| Status | Body | Meaning | What to do |
|---|---|---|---|
| 202 Accepted | `{"receiptId":"..."}` | Stored. We process it shortly after. | Done. Keep the receipt id for support. |
| 200 OK | `{"receiptId":"..."}` | We already have this event id; the receipt is the first one's. | Done. Do not send it again. |
| 400 Bad Request | problem | `X-Partner-Event-Id` missing or longer than 200 characters, or the body is not UTF-8. | Fix the request. Do not retry as is. |
| 401 Unauthorized | `Unauthorized.` only | The key, partner, event type, timestamp or signature was not accepted. We do not say which. | Check the key id, the secret, your clock and the signing steps. Do not retry as is. |
| 413 Payload Too Large | problem | Body over 256 KB. | Send less. |
| 429 Too Many Requests | problem, `Retry-After` header | Over your rate limit. | Wait `Retry-After` seconds, then retry. |
| 5xx, timeout, no answer | — | Our side or the network failed; the event may or may not be stored. | Retry (below). |

Once you have a 200 or 202, the event is ours: processing it is our job, and a problem there never comes back to you
as an error. If we cannot process it, an operator fixes the cause and replays it.

## 5. Retries

- Retry on 429, 5xx, timeouts and connection errors; never on 400, 401 or 413.
- Use the **same `X-Partner-Event-Id`** and the same body. Sign again with a **new timestamp** each attempt (an old
  timestamp falls out of the 5-minute window).
- Back off: for example 1 s, 5 s, 30 s, 2 min, 10 min, then every 30 minutes, for up to 24 hours. Add some random
  jitter. On 429 wait at least `Retry-After`.
- Events may arrive at our side in a different order than you sent them, so do not rely on order between events.

## 6. Checklist before going live

- [ ] Secret stored in a secret store, not in code or logs.
- [ ] Clock synchronised (NTP).
- [ ] Body signed and sent byte for byte the same.
- [ ] Event ids unique and reused on retries.
- [ ] Retries only on 429 / 5xx / network errors, with back-off.
- [ ] Your outgoing addresses given to us if you want an IP allow-list.
- [ ] A test event sent to our test environment and its receipt id confirmed with us.
- [ ] For queries: the URL signed and sent as the same string; a test query answered in our test environment.

## 7. Queries

A query asks us something and waits for the answer (within 5 seconds). It uses the same key, secret, timestamp window
and rate limit as events; only the signed message is different, because a query has no body.

```
GET /partners/v1/queries/{queryName}?<parameters>
X-Partner-Key: <key id>
X-Partner-Timestamp: <Unix time in seconds>
X-Partner-Signature: sha256=<lowercase hex HMAC-SHA256>
```

No `X-Partner-Event-Id` (a query changes nothing, so asking again is always safe). Each parameter at most once; the path
and query string together at most 2,048 characters.

### Query `customer-status`

Whether any Company customer has a tax number, and where that number stands. Nothing else about the customer is
returned.

```
GET /partners/v1/queries/customer-status?taxNumber=300123456700003
```

```json
{ "exists": true, "status": "verified" }
```

| Field | Rules |
|---|---|
| `taxNumber` (parameter) | Required. 3–30 letters, digits or `-` (spaces are removed, letters upper-cased). No other parameter is accepted. |
| `exists` | `true` when at least one customer has the number. |
| `status` | `verified` (the registry confirmed it), `unverified` (saved without a check), `revoked` (withdrawn later), or `null` when `exists` is `false`. With several customers: `verified` if any is, else `revoked` if any is, else `unverified`. |

### Signing a query

1. Take the timestamp you put in `X-Partner-Timestamp`, exactly as sent.
2. Take the method in upper case (`GET`), the path and the query string **exactly as you send them** (the same
   percent-encoding, the same parameter order), with nothing between them:
   `GET/partners/v1/queries/customer-status?taxNumber=300123456700003`.
3. Build the message: `timestamp + "." + that`, for example
   `1765526400.GET/partners/v1/queries/customer-status?taxNumber=300123456700003`.
4. HMAC-SHA256 with your secret, as for events; send `X-Partner-Signature: sha256=<64 lowercase hex characters>`.

Build the URL once, sign it, and send that same string: a client library that re-encodes or reorders the query after you
signed it makes the signature fail.

```bash
KEY_ID='pk-3f9c0a1b2c3d4e5f60718293'
SECRET='<your secret>'
TARGET='/partners/v1/queries/customer-status?taxNumber=300123456700003'
TS=$(date +%s)
SIG=$(printf '%s.GET%s' "$TS" "$TARGET" | openssl dgst -sha256 -hmac "$SECRET" -hex | sed 's/^.*= //')

curl -sS "https://partners.example.com$TARGET" \
  -H "X-Partner-Key: $KEY_ID" \
  -H "X-Partner-Timestamp: $TS" \
  -H "X-Partner-Signature: sha256=$SIG"
```

```csharp
static async Task<HttpResponseMessage> AskAsync(HttpClient http, string keyId, string secret, string taxNumber)
{
    var target = "/partners/v1/queries/customer-status?taxNumber=" + Uri.EscapeDataString(taxNumber);
    var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
    var message = Encoding.UTF8.GetBytes(timestamp + ".GET" + target);
    var signature = "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), message));

    using var request = new HttpRequestMessage(HttpMethod.Get, target);
    request.Headers.Add("X-Partner-Key", keyId);
    request.Headers.Add("X-Partner-Timestamp", timestamp);
    request.Headers.Add("X-Partner-Signature", signature);
    return await http.SendAsync(request);
}
```

### Answers to a query

| Status | Body | Meaning | What to do |
|---|---|---|---|
| 200 OK | the query's JSON | The answer. | Done. |
| 400 Bad Request | problem with a `detail` | A parameter is missing, not valid, unknown or given twice. | Fix the request. Do not retry as is. |
| 401 Unauthorized | `Unauthorized.` only | The key, partner, timestamp or signature was not accepted. We do not say which. | Check the key id, the secret, your clock and the signing steps (section 7). |
| 403 Forbidden | problem | Signed correctly, but this query is not allowed for you. | Ask us to allow it. |
| 414 URI Too Long | problem | Path and query over 2,048 characters. | Send less. |
| 429 Too Many Requests | problem, `Retry-After` header | Over your rate limit. | Wait `Retry-After` seconds, then retry. |
| 503 Service Unavailable | problem with `errorId` | We could not answer within 5 seconds. | Retry with back-off; quote the `errorId` if it keeps failing. |
| other 5xx, timeout | — | Our side or the network failed. | Retry with back-off. |

Retry queries like events (section 5), signing each attempt with a new timestamp. Answers are not cached on our side:
a change (for example a revoked number) shows in the next answer.
