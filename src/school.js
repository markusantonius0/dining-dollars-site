// Everything specific to the school. Another TouchNet school changes these.
export const SCHOOL = {
  // TouchNet page that lists the account balances (it sends you to the school's sign-in first)
  fundsUrl: 'https://secure.touchnet.net/C23265_oneweb/Deposit',
  // the account's name on that page
  account: 'DININGDOLLARS',
  // boxes on the school's sign-in page
  usernameBox: '#userNameInput',
  passwordBox: '#passwordInput',
  signInButton: '#submitButton',
  errorText: '#errorText',
  timeZone: 'America/Chicago',
  // local hours of the automatic updates; the cron line in wrangler.jsonc must cover them
  updateHours: [9, 21],
};
