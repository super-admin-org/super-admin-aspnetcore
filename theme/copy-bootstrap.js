// Copies the Bootstrap JS bundle (with Popper) next to the CSS, at the path the layouts load.
const fs = require('fs');
const path = require('path');
const target = path.join(__dirname, '..', 'src', 'SuperAdmin.Rbac', 'wwwroot', 'bootstrap5', 'bootstrap.bundle.min.js');
fs.copyFileSync(require.resolve('bootstrap/dist/js/bootstrap.bundle.min.js'), target);
console.log('copied', target);
