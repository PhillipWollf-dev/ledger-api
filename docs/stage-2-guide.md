# Stage 2 guide: login and ownership

## Two questions, two words

- **Authentication (401):** who are you?
- **Authorization (403, or 404 here):** are you allowed to do this?

`Program.cs` runs them in that order: `UseAuthentication()`, then `UseAuthorization()`.

## Upgrading from stage 1

Stage 1 accounts have no owner, so the new migration refuses to run on them. If yours is only
test data, delete the local database and start again. **This erases it:**

```bash
docker compose down -v
docker compose up -d
dotnet ef database update --project src/Ledger.Api
```

## What happens at login

1. **`Controllers/AuthController.cs`** receives the email and password.
2. **`Services/AuthService.cs`** finds the user. Identity hashes the password you sent with the
   stored salt and compares the hashes. The password itself is never stored.
3. Five wrong passwords lock the account for 5 minutes.
4. **`Auth/TokenService.cs`** makes a JWT: three parts, `header.payload.signature`.
   - The payload holds your user id (`sub`) and an expiry. **Anyone can read it.** Paste one of
     your own local tokens into a JWT decoder and look.
   - The signature is made with `Jwt:Key`. Change one character of the payload and it no longer
     matches.

## What happens on every other request

1. The JWT middleware checks the signature, algorithm, issuer, audience and expiry
   (**`Auth/JwtOptions.cs`**). No database lookup is needed.
2. The fallback policy returns 401 if there's no valid token.
3. **`Auth/CurrentUser.cs`** reads the user id from the verified token. It's never taken from the
   URL or body, because the caller controls those.
4. **`Data/LedgerDbContext.cs`** adds `WHERE "UserId" = …` to every query through
   `HasQueryFilter`. Run the app and watch the SQL in the console.

## Questions you should be able to answer

1. Why hash passwords instead of encrypting them? What does the salt do?
2. Is a JWT encrypted? What must you never put in one?
3. What could someone do if they got hold of `Jwt:Key`?
4. Why does the server refuse any algorithm except HS256?
5. How would you sign someone out right now, before their token expires? What would it cost?
6. Why return 404 rather than 403 for another user's account?
7. What's the risk of writing `Where(a => a.UserId == userId)` by hand in every query?
   When is a query filter a disadvantage? *(Think of an admin report, or stage 4's background job.)*
8. Why is `CurrentUser` scoped and `TokenService` a singleton?

## Make it yours

Do these without AI.

1. **Break it.** Delete the two `HasQueryFilter` lines and run the tests. Read what fails and
   explain why. Put them back.
2. **Add `GET /api/auth/me`**, returning your id and email. Note that `AuthController` is
   `[AllowAnonymous]`: what do you have to do so this one needs a token?
3. **Add `POST /api/auth/change-password`** with `UserManager.ChangePasswordAsync`. Does your old
   token still work afterwards? Should it?
4. **Explain the login flow out loud in two minutes**, from the password box to the first
   account list. It's a common interview question.
