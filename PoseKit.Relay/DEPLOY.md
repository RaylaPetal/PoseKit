# Deploying the PoseKit relay

The relay is one Cloudflare Worker, `posekit-relay`, with three Durable Object classes (`DeviceHub`, `CharacterInbox`,
`Budget`) and no D1 or R2. Released plugin builds connect to the fixed address in `PoseKit/Relay/RelaySocket.cs`
(`RelayOrigin`): `https://posekit-relay.oathbound.workers.dev`. Players can't change it.

It runs on the same Cloudflare account as Oathbound's relay but is a separate Worker: deploying or breaking one never
touches the other. There is no separate testing relay; try changes with `npm test` and `npm run dev` first.

Run everything from `PoseKit.Relay/`:

```bash
npm install
```

## 1. Log in

```bash
npx wrangler login
npx wrangler whoami
```

`whoami` should show the account Oathbound's relay is on.

## 2. Check

```bash
npm run typecheck
npm run lint
npm test
```

`npm test` runs the relay in the local Workers runtime, including `test/vectors.spec.ts`, which checks the shared
protocol vectors the C# client is also checked against.

## 3. Deploy

```bash
npm run deploy
```

It prints `https://posekit-relay.oathbound.workers.dev` at the end. A new Durable Object class needs a new
`[[migrations]]` entry in `wrangler.toml`; never edit or remove an existing one.

## 4. Watch it

```bash
npx wrangler tail
```

or Cloudflare dashboard → Workers & Pages → `posekit-relay` → Logs. Logs are sampled at 10%.

What gets billed is Durable Object duration: 128 MB for every second an object is awake. A hub hibernates between
messages, so a healthy one is awake well under a second per connection. To see usage against the plan (400,000 GB-s
and 1M requests per billing period):

```bash
scripts/usage.sh              # yesterday's top hubs, last 14 days of totals
scripts/usage.sh 2026-11-27 7 # a given day, 7 days of totals
```

It's read-only (GraphQL analytics with wrangler's login). A hub with tens of awake seconds per connection isn't
hibernating. Hubs log a sampled `{"diag":"hub",…}` line on connect, close and alarm (socket counts by state, held
frames, alarm set). To follow one device, use the first 8 characters from the `device` column:

```bash
npx wrangler tail posekit-relay --format json --search 2a3483e6
```

## Pause the relay (stop all cost)

Workers Paid has no spending cap. If Durable Object usage heads past what the plan includes, pause the relay:

```bash
npx wrangler deploy --env="" --var RELAY_PAUSED:1
```

While paused, the Worker answers every socket upgrade with `503` (`Retry-After: 600`) before any Durable Object is
addressed, so nothing is billed beyond plain Worker requests. Players see "The pairing service can't be reached right
now", and local posing keeps working. Current clients retry every 10 minutes; older ones every minute or so.

To resume, deploy normally. `wrangler.toml` sets `RELAY_PAUSED = "0"`, so any `npm run deploy` also ends a pause:

```bash
npm run deploy
```

## Limits

`wrangler.toml` sets `DAILY_BUDGET` (live units per UTC day across the whole relay: socket opens, frames, invites) and
`BUDGET_SAMPLING` (1 in N units is charged). Per-device limits (20 frames per 10 s, 600 per hour) are in
`protocol/constants.json`. Over a limit, clients show "slow down" or "pairing service busy" instead of failing silently.

## Protocol vectors

`protocol/vectors.json` is generated once by `node scripts/make-vectors.mjs` and committed. Re-running it makes new
keys and nonces; only do that when the protocol changes, and update the C# check with it.
