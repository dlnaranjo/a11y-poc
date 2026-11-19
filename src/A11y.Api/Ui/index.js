/* Sign in, start a scan, list recent scans. */
(function () {
  'use strict';

  const A = window.A11y;
  const h = A.h;
  const signin = document.getElementById('signin');
  const app = document.getElementById('app');
  const pages = document.getElementById('pages');
  const summary = document.getElementById('form-errors');
  let counter = 0;

  function value(id) {
    const field = document.getElementById(id);
    return field ? field.value.trim() : '';
  }

  // ---- sign in ----

  function showSignIn() {
    signin.hidden = false;
    app.hidden = true;
  }

  async function showApp(focusHeading) {
    signin.hidden = true;
    app.hidden = false;
    A.wireSignOut();
    if (!pages.querySelector('.page-row')) {
      addPageRow(false);
    }

    await loadProfiles();
    await loadRecent();
    if (focusHeading) {
      document.getElementById('new-title').focus();
      A.announce('Signed in. You can start a new scan.');
    }
  }

  document.getElementById('signin-form').addEventListener('submit', async function (event) {
    event.preventDefault();
    const input = document.getElementById('key');
    const error = document.getElementById('signin-error');
    error.hidden = true;
    input.removeAttribute('aria-invalid');

    function fail(message) {
      error.textContent = message;
      error.hidden = false;
      input.setAttribute('aria-invalid', 'true');
      input.setAttribute('aria-describedby', 'signin-error key-hint');
      input.focus();
    }

    // A key copied from a chat often comes with a space or a line break at the end.
    const typedKey = input.value.trim();
    if (!typedKey) {
      fail('Enter the API key.');
      return;
    }

    const result = await A.api('/api/session', { method: 'POST', body: { key: typedKey } });
    if (result.ok) {
      input.value = '';
      await showApp(true);
      return;
    }

    fail(result.status === 429 ? 'Too many wrong keys. Wait a minute and try again.' : 'That key was not accepted.');
  });

  // ---- saved sessions ----

  const sessionBox = document.getElementById('session-box');
  const sessionSelect = document.getElementById('session');
  const sessionDetail = document.getElementById('session-detail');
  const crawlBox = document.getElementById('crawl');
  const crawlFieldset = document.getElementById('crawl-box');
  const profileHosts = {};
  const STEPS_HINT = 'A list of actions: click, fill, press or waitFor, each with a CSS selector. Example: [{"action":"fill","selector":"#q","value":"shoes"},{"action":"click","selector":"#go"}]';
  const STEPS_HINT_SESSION = 'With a saved session only waitFor is allowed, to wait for something that is on the page only when you are signed in. Example: [{"action":"waitFor","selector":"nav"}]';
  const URL_HINT = 'Starts with https:// or http://. Only public addresses can be scanned.';

  function usingSession() {
    return sessionSelect.value !== '';
  }

  function urlHint() {
    return usingSession()
      ? 'Starts with https://. It must be on one of these hosts: ' + (profileHosts[sessionSelect.value] || []).join(', ') + '.'
      : URL_HINT;
  }

  function stepsHint() {
    return usingSession() ? STEPS_HINT_SESSION : STEPS_HINT;
  }

  async function loadProfiles() {
    const result = await A.api('/api/profiles');
    const profiles = result.ok && Array.isArray(result.data) ? result.data : [];
    profiles.forEach(function (profile) {
      profileHosts[profile.name] = profile.hosts || [];
      if (!sessionSelect.querySelector('option[value="' + profile.name + '"]')) {
        sessionSelect.appendChild(h('option', { value: profile.name, text: profile.name + ' (' + (profile.hosts || []).join(', ') + ')' }));
      }
    });

    sessionBox.hidden = profiles.length === 0;
  }

  sessionSelect.addEventListener('change', function () {
    const chosen = usingSession();
    crawlFieldset.hidden = chosen;
    if (chosen) {
      crawlBox.checked = false;
      document.getElementById('crawl-options').hidden = true;
    }

    sessionDetail.hidden = !chosen;
    sessionDetail.textContent = chosen
      ? 'Only the pages you list are opened, once each, with a pause between them, on these hosts: ' + (profileHosts[sessionSelect.value] || []).join(', ') + '. Following links is turned off.'
      : '';
    document.querySelectorAll('[id^="page-url-hint-"]').forEach(function (hint) { hint.textContent = urlHint(); });
    document.querySelectorAll('[id^="page-steps-hint-"]').forEach(function (hint) { hint.textContent = stepsHint(); });
    A.announce(chosen
      ? 'Saved session chosen. Following links is turned off and only the pages you list are scanned.'
      : 'No saved session. The scan is made as a visitor who is not signed in.');
  });

  // ---- the pages of a new scan ----

  function addPageRow(moveFocus) {
    counter += 1;
    const n = counter;
    const row = h('fieldset', { class: 'page-row', 'data-index': n },
      h('legend', { text: 'Page' }),
      h('div', { class: 'field' },
        h('label', { for: 'page-name-' + n, text: 'Page name' }),
        h('input', { id: 'page-name-' + n, type: 'text', maxlength: 100, autocomplete: 'off' })),
      h('div', { class: 'field' },
        h('label', { for: 'page-url-' + n }, 'Address (URL) ', h('span', { class: 'required', text: '(required)' })),
        h('p', { id: 'page-url-hint-' + n, class: 'hint', text: urlHint() }),
        h('input', { id: 'page-url-' + n, type: 'url', autocomplete: 'off', 'aria-describedby': 'page-url-hint-' + n })),
      h('details', null,
        h('summary', { text: 'Steps to run before the scan (optional)' }),
        h('div', { class: 'field' },
          h('label', { for: 'page-steps-' + n, text: 'Steps as JSON' }),
          h('p', { id: 'page-steps-hint-' + n, class: 'hint', text: stepsHint() }),
          h('textarea', { id: 'page-steps-' + n, rows: 4, spellcheck: 'false', 'aria-describedby': 'page-steps-hint-' + n }))),
      h('button', { type: 'button', class: 'remove', onclick: function () { removePageRow(row); } }, 'Remove page'));

    pages.appendChild(row);
    renumber();
    if (moveFocus) {
      document.getElementById('page-name-' + n).focus();
      A.announce('Page ' + pages.querySelectorAll('.page-row').length + ' added.');
    }
  }

  function removePageRow(row) {
    row.remove();
    renumber();
    document.getElementById('add-page').focus();
    A.announce('Page removed. ' + pages.querySelectorAll('.page-row').length + ' pages left.');
  }

  // Keeps the names that people hear in step with the position of each page.
  function renumber() {
    const rows = Array.from(pages.querySelectorAll('.page-row'));
    rows.forEach(function (row, index) {
      const position = index + 1;
      row.querySelector('legend').textContent = 'Page ' + position;
      const remove = row.querySelector('button.remove');
      remove.textContent = 'Remove page ' + position;
      remove.hidden = rows.length === 1;
    });
  }

  document.getElementById('add-page').addEventListener('click', function () {
    addPageRow(true);
  });

  // ---- following links ----

  const crawlOptions = document.getElementById('crawl-options');

  crawlBox.addEventListener('change', function () {
    crawlOptions.hidden = !crawlBox.checked;
    A.announce(crawlBox.checked ? 'The options to find more pages are shown.' : 'The options to find more pages are hidden.');
  });

  // ---- start a scan ----

  document.getElementById('new-scan').addEventListener('submit', async function (event) {
    event.preventDefault();
    summary.hidden = true;
    const problems = [];
    const rows = Array.from(pages.querySelectorAll('.page-row'));

    const requestPages = rows.map(function (row, index) {
      const n = row.dataset.index;
      const page = { name: value('page-name-' + n), url: value('page-url-' + n) };
      if (!page.url) {
        problems.push({ message: 'Enter the address of page ' + (index + 1) + '.', field: 'page-url-' + n });
      }

      const rawSteps = value('page-steps-' + n);
      if (rawSteps) {
        try {
          const steps = JSON.parse(rawSteps);
          if (!Array.isArray(steps)) {
            throw new Error('not a list');
          }

          page.steps = steps;
        } catch (error) {
          problems.push({ message: 'The steps of page ' + (index + 1) + ' must be a JSON list.', field: 'page-steps-' + n });
        }
      }

      return page;
    });

    const rate = Number(value('rate'));
    if (value('rate') === '' || !(rate >= 0)) {
      problems.push({ message: 'Enter an hourly rate of zero or more.', field: 'rate' });
    }

    let crawl = null;
    if (crawlBox.checked && !usingSession()) {
      const maxPages = Number(value('crawl-max-pages'));
      if (value('crawl-max-pages') === '' || !Number.isInteger(maxPages) || maxPages < rows.length || maxPages > 30) {
        problems.push({
          message: 'Enter the most pages as a whole number from ' + rows.length + ' (the pages you listed) to 30.',
          field: 'crawl-max-pages',
        });
      }

      const excluded = value('crawl-exclude').split('\n').map(function (line) { return line.trim(); }).filter(Boolean);
      if (excluded.some(function (path) { return path.charAt(0) !== '/'; })) {
        problems.push({ message: 'Each path not to follow must start with a slash, for example /admin.', field: 'crawl-exclude' });
      }

      crawl = { maxPages: maxPages, maxDepth: Number(value('crawl-depth')) };
      if (document.getElementById('crawl-folder').checked) {
        crawl.stayInFolder = true;
      }

      if (excluded.length) {
        crawl.excludePaths = excluded;
      }
    }

    if (problems.length) {
      A.showProblems(summary, problems);
      return;
    }

    const request = {
      name: value('scan-name'),
      pages: requestPages,
      rateCard: { hourlyRate: rate, currency: value('currency') || 'USD' },
    };
    if (crawl) {
      request.crawl = crawl;
    }
    if (usingSession()) {
      request.profile = sessionSelect.value;
    }
    request.target = { version: value('wcag-version'), level: value('wcag-level') };
    if (document.getElementById('best-practice').checked) {
      request.tags = ['best-practice'];
    }

    const start = document.getElementById('start');
    start.disabled = true;
    const result = await A.api('/api/scans', { method: 'POST', body: request });
    if (result.status === 202 && result.data) {
      window.location.href = '/scan?id=' + encodeURIComponent(result.data.id);
      return;
    }

    start.disabled = false;
    if (result.status === 401) {
      showSignIn();
      return;
    }

    A.showProblems(summary, [{ message: (result.data && result.data.error) || 'The scan could not be started.', field: null }]);
  });

  // ---- recent scans ----

  async function loadRecent() {
    const result = await A.api('/api/scans');
    const table = document.getElementById('recent');
    const empty = document.getElementById('recent-empty');
    const body = table.querySelector('tbody');
    A.clear(body);

    const scans = result.ok && Array.isArray(result.data) ? result.data : [];
    table.hidden = scans.length === 0;
    empty.hidden = scans.length !== 0;
    scans.forEach(function (scan) {
      const estimate = scan.summary
        ? A.hours(scan.summary.hoursLow) + ' to ' + A.hours(scan.summary.hoursHigh) + ' hours'
        : 'not yet';
      body.appendChild(h('tr', null,
        h('th', { scope: 'row' }, h('a', { href: '/scan?id=' + encodeURIComponent(scan.id), text: scan.name })),
        h('td', { text: A.sentenceCase(scan.status) }),
        h('td', { text: A.formatDate(scan.createdAt) }),
        h('td', { text: scan.summary ? String(scan.summary.failedRules) : 'not yet' }),
        h('td', { text: estimate })));
    });
  }

  (async function start() {
    const session = await A.api('/api/session');
    if (session.data && session.data.signedIn) {
      await showApp(false);
    } else {
      showSignIn();
    }
  })();
})();
