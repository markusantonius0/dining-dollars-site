# Dining Dollars

Your Benedictine dining dollars on your own private page: the balance, what you've spent this week out of your
weekly allowance, and a chart of the semester. It checks TouchNet for you at 9 AM and 9 PM. It's free, and your PC can be off.

## Get it (Windows, about 5 minutes)

### [Download DiningDollarsSetup.exe](https://github.com/markusantonius0/dining-dollars-site/releases/latest/download/DiningDollarsSetup.exe)

1. **Open the download.** Windows doesn't know this app yet, so it may stop you once:
   - The browser says it "isn't commonly downloaded": choose **Keep**.
   - A blue box says "Windows protected your PC": click **More info**, then **Run anyway**.
2. **Pick where it lives:**

   | | On my website | Only on this PC |
   |---|---|---|
   | You need | A website on [Cloudflare](https://dash.cloudflare.com/sign-up) (free) | Nothing |
   | Address | diningdollars.yoursite.com, or any name you like | diningdollars.com, or any name you like |
   | Works on | Your phone and any computer | This PC only, while it's on |

3. **Fill in the boxes.** Setup signs in to TouchNet once and shows your balance before it goes on.
4. **Click Install**, then **Open Dining Dollars**.

## Good to know

- **On my website:** only you can open it. You sign in with the email you typed, and everyone else sees a sign-in page. When
  Setup connects to Cloudflare it can list your domains and add the page, its storage and its lock. It disconnects when it's
  done. Cloudflare may ask you to pick its free plan for sign-in pages first, and Setup opens that page for you.
- **Only on this PC:** the address is one line in Windows' own address list, so Windows asks for permission once. Nobody
  else can open it, not even on your Wi-Fi. If a real website has the same name, this PC opens Dining Dollars instead until
  you uninstall it. It starts by itself with Windows, and catches up if the PC was off at 9.
- **Your login** is only sent to the school's sign-in page. It's kept in your own Cloudflare account, or on your PC locked to
  your Windows account. Whoever shared this with you can't see it or your balance.
- **New school password?** Run Setup again and type the new one. After a wrong password it stops trying by itself, so your
  school account doesn't get locked.
- **New semester?** Open **Semester settings** on the page.
- **Uninstall:** Windows Settings, Apps, Dining Dollars. On a PC-only setup that removes everything, including your history.
  A website stays until you delete it in Cloudflare.

## Not on Windows?

<details>
<summary>Set it up from the browser instead (about 10 minutes, needs a GitHub account)</summary>

**1. Install it.**

[![Deploy to Cloudflare](https://deploy.workers.cloudflare.com/button)](https://deploy.workers.cloudflare.com/?url=https://github.com/markusantonius0/dining-dollars-site)

Connect GitHub if it asks, and keep the new repository **private**. Enter your school username (like
`you@ravens.benedictine.edu`) and password, leave the rest as it is, and click **Create and deploy**.

**2. Lock it.** In [Cloudflare](https://dash.cloudflare.com/?to=/:account/workers-and-pages), open the new app, then the
**Access** tab. Click **Protect this Worker behind Access**, choose **All traffic** and **Cloudflare account**, and click
**Apply Access**. The page shows only "This page is locked" until you do this.

**3. Give it an address.** In the same app: **Settings**, **Domains & Routes**, **Add**, **Custom domain**.

**4. Open it**, sign in, fill in the semester, and tap **Refresh**.

</details>

## For tinkering

- `npm install`, then `npm run dev` for a preview with made-up data at http://localhost:8788, and `npm test`.
- `npm run installer` builds the installer with the compiler that comes with Windows. `npm run test:installer` clicks through
  it against a pretend Cloudflare.
- Colours are in `public/theme.css`. Another TouchNet school changes `src/school.js`.
