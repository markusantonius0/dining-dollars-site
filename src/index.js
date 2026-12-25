// The Worker Cloudflare runs: the page's files plus the routes in app.js.
import page from '../public/page.html';
import head from '../public/head.html';
import header from '../public/header.html';
import footer from '../public/footer.html';
import lockedPage from '../public/locked.html';
import theme from '../public/theme.css';
import styles from '../public/styles.css';
import client from '../public/client.js';
import menu from '../public/menu.js';
import favicon from '../public/favicon.svg';
import touchIcon from '../public/apple-touch-icon.png';
import { createApp } from './app.js';

const html = page.replace('<!--HEAD-->', () => head).replace('<!--HEADER-->', () => header).replace('<!--FOOTER-->', () => footer);
const CSS = 'text/css; charset=utf-8';
const JS = 'text/javascript; charset=utf-8';

export default createApp({
  lockedPage,
  files: {
    '/': { body: html, type: 'text/html; charset=utf-8' },
    '/theme.css': { body: theme, type: CSS },
    '/styles.css': { body: styles, type: CSS },
    '/client.js': { body: client, type: JS },
    '/menu.js': { body: menu, type: JS },
    '/favicon.svg': { body: favicon, type: 'image/svg+xml' },
    '/apple-touch-icon.png': { body: touchIcon, type: 'image/png' },
  },
});
