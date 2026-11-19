/* One scan: waits for it to finish, then shows the summary, the estimate, the downloads and the findings. */
(function () {
  'use strict';

  const A = window.A11y;
  const h = A.h;
  const id = new URLSearchParams(window.location.search).get('id') || '';
  let lastState = '';
  let rendered = false;

  function showError(message) {
    const error = document.getElementById('scan-error');
    error.textContent = message;
    error.hidden = false;
    document.getElementById('scan-state').hidden = true;
  }

  function fact(term, description) {
    return [h('dt', { text: term }), h('dd', { text: description })];
  }

  async function load() {
    const result = await A.api('/api/scans/' + id);
    if (result.status === 401) {
      window.location.href = '/';
      return;
    }

    if (!result.ok || !result.data) {
      showError('There is no scan with that id. It may have been deleted to make room for newer ones.');
      return;
    }

    const scan = result.data;
    document.title = 'Scan: ' + scan.name + ' - a11y-poc';
    document.getElementById('scan-title').textContent = 'Scan: ' + scan.name;
    document.getElementById('scan-note').hidden = !scan.savedSession;

    // Only a change of state is announced; polling in silence avoids chatter for screen reader users.
    if (scan.status !== lastState) {
      lastState = scan.status;
      const text = {
        queued: 'The scan is waiting for its turn.',
        running: 'The scan is running.',
        completed: 'The scan is finished.',
        failed: 'The scan failed.',
      }[scan.status] || scan.status;
      document.getElementById('scan-state').textContent = text;
      A.announce(text);
    }

    if (scan.status === 'queued' || scan.status === 'running') {
      window.setTimeout(load, 2000);
      return;
    }

    if (scan.status === 'failed') {
      showError(scan.error || 'The scan failed.');
      return;
    }

    if (!rendered) {
      rendered = true;
      await render(scan);
    }
  }

  async function render(scan) {
    const summary = scan.summary;
    const facts = document.getElementById('summary');
    A.clear(facts);
    [
      fact('Pages scanned', summary.pagesScanned + ' of ' + summary.pages),
      fact('Failed rules', summary.failedRules + ', in ' + A.plural(summary.places, 'place')),
      fact('Critical', A.plural(summary.rulesByImpact.critical, 'rule')),
      fact('Serious', A.plural(summary.rulesByImpact.serious, 'rule')),
      fact('Moderate', A.plural(summary.rulesByImpact.moderate, 'rule')),
      fact('Minor', A.plural(summary.rulesByImpact.minor, 'rule')),
      fact('For a person to review', A.plural(summary.needsReview, 'rule') + ' the engine could not decide'),
      fact('Started', A.formatDate(scan.startedAt)),
    ].forEach(function (pair) {
      pair.forEach(function (node) {
        facts.appendChild(node);
      });
    });

    const estimate = document.getElementById('estimate');
    A.clear(estimate);
    estimate.appendChild(h('tr', null, h('th', { scope: 'row', text: 'Total, low end' }),
      h('td', { text: A.hours(summary.hoursLow) + ' hours, ' + A.money(summary.costLow) + ' ' + summary.currency })));
    estimate.appendChild(h('tr', null, h('th', { scope: 'row', text: 'Total, high end' }),
      h('td', { text: A.hours(summary.hoursHigh) + ' hours, ' + A.money(summary.costHigh) + ' ' + summary.currency })));

    document.getElementById('link-report').href = scan.links.report;
    document.getElementById('link-csv').href = scan.links.findingsCsv;
    document.getElementById('link-json').href = scan.links.scanJson;
    document.getElementById('link-manual').href = '/manual?id=' + encodeURIComponent(scan.id);
    document.getElementById('manual-state').textContent = summary.manualReviewIncluded
      ? 'A manual review is included in the report and in the estimate.'
      : 'No manual review yet. Automatic tools find only part of the problems; the review made with a screen reader is the part that cannot be replaced.';

    document.getElementById('results').hidden = false;
    document.getElementById('scan-title').focus();

    const findings = await A.api(scan.links.scanJson);
    renderFindings(findings.ok && findings.data ? findings.data.findings || [] : []);
  }

  function renderFindings(findings) {
    const container = document.getElementById('findings');
    A.clear(container);
    if (findings.length === 0) {
      container.appendChild(h('p', { text: 'The engine found no failures in the scanned pages. This does not mean the pages are accessible: automatic checks find only part of the problems.' }));
      return;
    }

    const body = h('tbody');
    findings.forEach(function (finding, index) {
      body.appendChild(h('tr', null,
        h('th', { scope: 'row' }, h('a', { href: '#finding-' + index, text: finding.help })),
        h('td', { text: A.sentenceCase(finding.impact) }),
        h('td', { text: wcagText(finding) }),
        h('td', { text: String(finding.instanceCount) }),
        h('td', { text: String(finding.pageCount) })));
    });

    container.appendChild(h('div', { class: 'table-scroll' },
      h('table', null,
        h('caption', { text: 'All failed rules, most severe first' }),
        h('thead', null, h('tr', null,
          h('th', { scope: 'col', text: 'Rule' }),
          h('th', { scope: 'col', text: 'Impact' }),
          h('th', { scope: 'col', text: 'WCAG' }),
          h('th', { scope: 'col', text: 'Places' }),
          h('th', { scope: 'col', text: 'Pages' }))),
        body)));

    findings.forEach(function (finding, index) {
      const instances = (finding.instances || []).slice(0, 5).map(function (instance) {
        return h('li', null,
          instance.pageName + ': ',
          h('code', { text: instance.selector }),
          instance.failureSummary ? h('br') : null,
          instance.failureSummary ? instance.failureSummary.split('\n').filter(Boolean).slice(0, 3).join(' ') : null);
      });

      container.appendChild(h('section', { class: 'finding', 'aria-labelledby': 'finding-' + index },
        h('h3', { id: 'finding-' + index, tabindex: '-1', text: finding.help }),
        h('dl', { class: 'facts' },
          fact('Rule', finding.ruleId), fact('Impact', A.sentenceCase(finding.impact)), fact('WCAG', wcagText(finding)),
          fact('Places', finding.instanceCount + ' on ' + finding.pageCount + ' page(s)')),
        h('p', { text: finding.description }),
        finding.helpUrl
          ? h('p', null, h('a', { href: finding.helpUrl, target: '_blank', rel: 'noopener', text: 'How to fix ' + finding.ruleId + ' (opens in a new tab)' }))
          : null,
        h('p', { text: 'First ' + instances.length + ' of ' + finding.instanceCount + ' places:' }),
        h('ul', null, instances)));
    });
  }

  function wcagText(finding) {
    if (finding.bestPracticeOnly) {
      return 'Best practice, not a WCAG criterion';
    }

    const criteria = finding.wcagCriteria && finding.wcagCriteria.length ? finding.wcagCriteria.join(', ') : 'no criterion listed';
    return finding.wcagLevel ? criteria + ' (level ' + finding.wcagLevel + ')' : criteria;
  }

  (async function start() {
    if (!/^[a-f0-9]{32}$/.test(id)) {
      showError('The address does not name a scan.');
      return;
    }

    if (await A.requireSession()) {
      await load();
    }
  })();
})();
