# Deploy to Azure

`infra/main.bicep` describes everything the API needs: a web app, a PostgreSQL server, and permission
for GitHub to deploy. You run it once. After that, every push to `main` that passes the tests goes live.

## What it costs

| Part | Size | Cost |
| --- | --- | --- |
| Web app | F1 | Free. 60 minutes of CPU a day, and it sleeps when idle |
| PostgreSQL | B1ms, 32 GB | Free for the first 12 months **on a new Azure account**. After that, or on an older account, you pay every month |

List prices in East US 2 in December 2026, before tax: the database is about **$16 a month** once it's no
longer free ($12.40 for the server, $3.70 for 32 GB). The B1 web app, which doesn't sleep, would add $12.40
and isn't needed.
Check your region in the [Azure calculator](https://azure.microsoft.com/pricing/calculator/). Three things to
know:

- The 12 free months are for people who have never had an Azure account. To keep them, you have to
  switch the account to pay-as-you-go within the first 30 days.
- **Set a budget alert first.** In the portal: Cost Management > Budgets > Add, for example 5 a month. It
  emails you. It doesn't stop anything.
- **Put a reminder in your calendar for month 11.** Then delete everything, or move the database
  somewhere else. The API works with any PostgreSQL; only the connection string changes.

Because the free web app sleeps, the first request after a while is slow. Recurring entries are
posted when it wakes up, with the right dates.

## 1. Before you start

- The code is in a **public** GitHub repository.
- An Azure account, and the Azure CLI. In PowerShell:

```powershell
winget install Microsoft.AzureCLI
```

Open a new PowerShell window, then sign in:

```powershell
az login
```

## 2. Get the repository's identity

Azure has to know exactly which repository may deploy. GitHub names it by its ids as well as its
name, so that nobody can take over an old name. Change the address to your own repository:

```powershell
$repo = Invoke-RestMethod https://api.github.com/repos/OWNER/REPO
$subject = "repo:$($repo.owner.login)@$($repo.owner.id)/$($repo.name)@$($repo.id):ref:refs/heads/main"
$subject
```

It should look like `repo:name@123/ledger-api@456:ref:refs/heads/main`.

## 3. Make two secrets

Run this twice, once for the database password and once for the key that signs logins. Save both in a
password manager. Never put them in the code or in a chat.

```powershell
$bytes = New-Object byte[] 32
[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
[Convert]::ToBase64String($bytes)
```

## 4. Create everything

Pick a name nobody else in Azure has, and a region near you:

```powershell
az group create --name ledger --location eastus2
```

```powershell
az deployment group create --resource-group ledger --name main --template-file infra/main.bicep --parameters appName=YOUR-APP-NAME "githubSubject=$subject" --confirm-with-what-if
```

It asks for the two secrets, shows what it's about to create, and waits for you to say yes. It takes
5 to 10 minutes.

## 5. Tell GitHub where to deploy

```powershell
az deployment group show --resource-group ledger --name main --query properties.outputs
```

In the repository on GitHub, open Settings > Secrets and variables > Actions > **Variables**, and add the
four values that start with `AZURE_`. They're ids, not secrets.

## 6. Deploy

On GitHub, open Actions > CI > the latest run on `main` > **Re-run all jobs**. When it's green, open
`https://YOUR-APP-NAME.azurewebsites.net`.

## If something goes wrong

| What you see | What to do |
| --- | --- |
| The deploy job is skipped | The variable `AZURE_WEBAPP_NAME` is missing, or the run isn't on `main` |
| `AADSTS700213`, no matching federated identity | The error shows the subject GitHub sent. Run step 4 again with exactly that |
| The region doesn't offer PostgreSQL or the F1 plan | Delete the group (below) and use another region |
| The last step can't reach `/health` | `az webapp log tail --resource-group ledger --name YOUR-APP-NAME` shows the app's own messages |

**Running step 4 again asks for the secrets again.** Enter the same ones. A new signing key signs everyone
out, and a new database password is applied to both sides.

## Delete everything

This stops all costs. **It also erases the database, and that can't be undone.**

```powershell
az group delete --name ledger
```
