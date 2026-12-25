// Only used when the top bar has a menu: closes it on Escape or a click elsewhere.
const menu = document.querySelector('.menu-details');
const button = menu && menu.querySelector('.menu-button');
if (menu && button) {
  menu.addEventListener('toggle', () => button.setAttribute('aria-label', menu.open ? 'Close menu' : 'Open menu'));
  document.addEventListener('click', event => { if (menu.open && !menu.contains(event.target)) menu.open = false; });
  document.addEventListener('keydown', event => {
    if (event.key === 'Escape' && menu.open) { menu.open = false; button.focus(); }
  });
}
