# Stage 6 guide: shipping

There's no database change, so upgrading only means running the new code. To put it online, follow
[deploy-azure.md](deploy-azure.md).

## 1. CI: a robot that checks every push

**`.github/workflows/ci.yml`** runs on a fresh machine at GitHub each time you push. It builds with
warnings as errors, checks the formatting, checks that you didn't forget a migration, and runs every
test. "It works on my machine" stops being an argument.

The tests start PostgreSQL in Docker, and GitHub's machines have Docker, so there's nothing to set up.
That's the payoff for using Testcontainers since stage 1.

## 2. CD: the same files, if the tests pass

The `deploy` job has `needs: test`, so a failing test means nothing is deployed. It doesn't build again:
it uploads the exact files that were tested.

**How does Azure know it's really your repository?** The old way was a password stored at GitHub. Here
there isn't one. For each run, GitHub signs a short token saying "this is repository X, branch main".
Azure was told to trust exactly that sentence, so it checks the signature and lets the job in for a few
minutes. You've seen this before: it's a JWT, like the one your own API issues in stage 2.

## 3. Infrastructure as code

**`infra/main.bicep`** lists what should exist in Azure. The alternative is clicking through the portal
and trying to remember what you clicked. A file can be read, reviewed, and run again.

## 4. Rate limiting

**`RateLimiting.cs`.** Two different attacks need two different defences:

| Attack | Defence |
| --- | --- |
| Many passwords for one account | Lockout after 5 (stage 2) |
| One common password for many accounts | 10 logins a minute per IP address (this stage) |

**The proxy trap:** in Azure, your app never talks to the caller. A front end does, and passes the
request on, so every caller seems to have the same address. One busy visitor would block everyone. The
front end adds the real address in a header, `X-Forwarded-For`, and the setting
`ASPNETCORE_FORWARDEDHEADERS_ENABLED` makes the app use it. Callers can write that header too, so only the
**last** address counts: that's the one Azure added.

## Questions you should be able to answer

1. What's the difference between CI and CD?
2. Why deploy the tested files instead of building again?
3. How can GitHub deploy to Azure without a stored password?
4. What's infrastructure as code, and what goes wrong without it?
5. Why isn't account lockout enough by itself? Why isn't an IP limit?
6. The limits are counted in memory. What changes with two servers?
7. When is running migrations at startup a bad idea?
8. What would you add before real customers used this? *(Email confirmation, refresh tokens, monitoring,
   tested backups, a private network for the database.)*

## Make it yours

Do these without AI.

1. **Make CI fail on purpose.** On a branch, break a test and push. Find the reason in the log. Then fix it.
2. **Get a 429.** Log in with a wrong password 11 times within a minute in Swagger. Look at `Retry-After`.
3. **Add `/health` details:** also return the app's version. What should you *not* put in there?
4. **Tell the whole story in three minutes**, from "someone posts an entry" to "it's in the database and
   can't be changed". Record yourself once. That's your interview answer to "tell me about a project".
