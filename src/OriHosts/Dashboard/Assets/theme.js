// Loaded before the page draws, so a chosen theme never flashes the other one first.
// 'light' or 'dark' is kept in this browser; anything else follows the system.
try {
  const theme = localStorage.getItem('orihosts.theme');
  if (theme === 'light' || theme === 'dark') document.documentElement.dataset.theme = theme;
} catch {
  // storage is off: follow the system
}
