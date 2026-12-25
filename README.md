# Dining Dollars

Your Benedictine dining dollars on your own private page: the balance, what you can spend each week, and a chart of the
semester. It signs in to TouchNet for you at 9 AM and 9 PM, and whenever you tap Refresh.

It runs on Cloudflare's free plan. Nothing to install, and no computer to leave on.

## Set it up (about 10 minutes)

You need a Cloudflare account (the one your site is on) and a GitHub account.

**1. Install it.** Click this button:

[![Deploy to Cloudflare](https://deploy.workers.cloudflare.com/button)](https://deploy.workers.cloudflare.com/?url=https://github.com/markusantonius0/dining-dollars-site)

- Connect GitHub if it asks, and keep the new repository **private**.
- Enter your school username (like `you@ravens.benedictine.edu`) and password.
- Leave everything else as it is, and click **Create and deploy**.

**2. Lock it, so only you can see it.** In [Cloudflare](https://dash.cloudflare.com/?to=/:account/workers-and-pages), open
the new app, then the **Access** tab. Click **Protect this Worker behind Access**, choose **All traffic** and
**Cloudflare account**, and click **Apply Access**. If Cloudflare asks you to set up Zero Trust first, pick the free plan.

The page shows only "This page is locked" until you do this.

**3. Give it an address on your site.** In the same app: **Settings**, **Domains & Routes**, **Add**, **Custom domain**.
Type something like `dining.yoursite.com`.

**4. Open it.** Sign in, enter your starting balance and the first and last day of the semester, and tap **Refresh**. On a
phone, add it to your Home Screen.

## Good to know

- **Your login** is saved as a secret in your own Cloudflare account. It's used only on the school's sign-in page, and
  whoever shared this with you can't see it or your balance.
- **New password?** In the app: **Settings**, **Variables and Secrets**, change `SCHOOL_PASSWORD`. Then tap Refresh. After
  a wrong password it stops trying by itself, so your school account doesn't get locked.
- **New semester?** Open **Semester settings** on the page and enter the new numbers.
- **Your own colours:** edit `public/theme.css` in your GitHub copy. Cloudflare publishes the change by itself. The top bar
  is in `public/header.html`.
- **Another school?** Change `src/school.js`. It works with TouchNet balance pages that use a simple username and password.

## For tinkering

`npm install`, then `npm run dev` for a preview with made-up data at http://localhost:8788, and `npm test`.
