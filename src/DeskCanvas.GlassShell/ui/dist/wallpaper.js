const wp = document.getElementById('wallpaper');
if (wp && (!wp.dataset.source || wp.dataset.source === 'host')) {
  wp.dataset.source = 'demo';
}

if (window.__TAURI__) {
  document.documentElement.dataset.shell = 'host';
}
