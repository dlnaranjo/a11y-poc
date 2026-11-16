/* The manual review form: one section per page or flow, with the checks a person answers and the findings they add. */
(function () {
  'use strict';

  const A = window.A11y;
  const h = A.h;
  const id = new URLSearchParams(window.location.search).get('id') || '';
  const form = document.getElementById('manual');
  const flows = document.getElementById('flows');
  const summary = document.getElementById('form-errors');
  let review = null;
  let counter = 0;

  const STATUSES = [
    ['notTested', 'Not tested yet'],
    ['pass', 'Passed'],
    ['fail', 'Failed'],
    ['notApplicable', 'Not applicable'],
  ];
  const IMPACTS = [
    ['minor', 'Minor'],
    ['moderate', 'Moderate'],
    ['serious', 'Serious'],
    ['critical', 'Critical'],
  ];

  function uid(prefix) {
    counter += 1;
    return prefix + '-' + counter;
  }

  function showError(message) {
    const error = document.getElementById('manual-error');
    error.textContent = message;
    error.hidden = false;
  }

  function options(list, selected) {
    return list.map(function (pair) {
      return h('option', { value: pair[0], selected: pair[0] === selected, text: pair[1] });
    });
  }

  /** A text field with a visible label and its own id. */
  function textField(label, value, className) {
    const fieldId = uid('f');
    const input = h('input', { id: fieldId, type: 'text', autocomplete: 'off', class: className || null });
    input.value = value || '';
    return { wrapper: h('div', { class: 'field' }, h('label', { for: fieldId, text: label }), input), input: input };
  }

  function areaField(label, value) {
    const fieldId = uid('f');
    const area = h('textarea', { id: fieldId, rows: 3 });
    area.value = value || '';
    return { wrapper: h('div', { class: 'field' }, h('label', { for: fieldId, text: label }), area), input: area };
  }

  function buildFlow(flow, position) {
    const state = { flow: flow, fields: {}, checks: [], findings: [] };
    const heading = h('h2', { id: uid('flow'), text: 'Page ' + position + ': ' + flow.flow });
    const section = h('section', { 'aria-labelledby': heading.id }, heading,
      h('p', null, h('code', { text: flow.url })));

    [['reviewer', 'Reviewer'], ['screenReader', 'Screen reader and version'], ['browser', 'Browser'], ['date', 'Date']].forEach(function (pair) {
      const field = textField(pair[1], flow[pair[0]]);
      state.fields[pair[0]] = field.input;
      section.appendChild(field.wrapper);
    });

    const body = h('tbody');
    flow.checks.forEach(function (check) {
      const statusId = uid('status');
      const notesId = uid('notes');
      const select = h('select', { id: statusId }, options(STATUSES, check.status));
      const notes = h('textarea', { id: notesId, rows: 2 });
      notes.value = check.notes || '';
      state.checks.push({ check: check, select: select, notes: notes });
      body.appendChild(h('tr', null,
        h('th', { scope: 'row' }, check.question, h('br'), h('span', { class: 'hint', text: 'WCAG ' + check.wcag })),
        h('td', null,
          h('label', { class: 'visually-hidden', for: statusId, text: 'Result: ' + check.question }),
          select),
        h('td', null,
          h('label', { class: 'visually-hidden', for: notesId, text: 'Notes: ' + check.question }),
          notes)));
    });

    section.appendChild(h('div', { class: 'table-scroll' },
      h('table', null,
        h('caption', { text: 'Checks for ' + flow.flow }),
        h('thead', null, h('tr', null,
          h('th', { scope: 'col', text: 'Check' }),
          h('th', { scope: 'col', text: 'Result' }),
          h('th', { scope: 'col', text: 'Notes' }))),
        body)));

    const findingsList = h('div', { class: 'findings-list' });
    const add = h('button', { type: 'button', text: 'Add a finding for ' + flow.flow });
    add.addEventListener('click', function () {
      addFinding(state, findingsList, { title: '', wcag: '', impact: 'moderate', steps: '', evidence: '' }, true, add);
    });
    section.appendChild(h('h3', { text: 'Findings' }));
    section.appendChild(findingsList);
    section.appendChild(h('p', null, add));
    flow.findings.forEach(function (finding) {
      addFinding(state, findingsList, finding, false, add);
    });

    return { section: section, state: state };
  }

  function addFinding(state, list, finding, moveFocus, addButton) {
    const title = textField('Title', finding.title);
    title.input.setAttribute('data-role', 'title');
    const wcag = textField('WCAG criterion (for example 2.1.2)', finding.wcag);
    const impactId = uid('impact');
    const impact = h('select', { id: impactId }, options(IMPACTS, (finding.impact || 'moderate').toLowerCase()));
    const steps = areaField('Steps to reproduce', finding.steps);
    const evidence = areaField('Evidence (a recording, a note or a link)', finding.evidence);
    const entry = { title: title.input, wcag: wcag.input, impact: impact, steps: steps.input, evidence: evidence.input };
    state.findings.push(entry);

    const fieldset = h('fieldset', { class: 'finding-entry' },
      h('legend', { text: 'Finding' }),
      title.wrapper,
      wcag.wrapper,
      h('div', { class: 'field' }, h('label', { for: impactId, text: 'Impact' }), impact),
      steps.wrapper,
      evidence.wrapper,
      h('button', { type: 'button', class: 'remove' }, 'Remove this finding'));
    fieldset.querySelector('button.remove').addEventListener('click', function () {
      state.findings.splice(state.findings.indexOf(entry), 1);
      fieldset.remove();
      renumberFindings(list);
      addButton.focus();
      A.announce('Finding removed.');
    });

    list.appendChild(fieldset);
    renumberFindings(list);
    if (moveFocus) {
      title.input.focus();
      A.announce('Finding added.');
    }
  }

  function renumberFindings(list) {
    Array.from(list.querySelectorAll('fieldset.finding-entry')).forEach(function (fieldset, index) {
      fieldset.querySelector('legend').textContent = 'Finding ' + (index + 1);
      fieldset.querySelector('button.remove').textContent = 'Remove finding ' + (index + 1);
    });
  }

  let built = [];

  function render() {
    A.clear(flows);
    built = review.flows.map(function (flow, index) {
      return buildFlow(flow, index + 1);
    });
    built.forEach(function (item) {
      flows.appendChild(item.section);
    });
    form.hidden = false;
  }

  /** Reads the form back into the shape the API expects. */
  function collect() {
    return {
      name: review.name,
      flows: built.map(function (item) {
        const state = item.state;
        return {
          flow: state.flow.flow,
          url: state.flow.url,
          reviewer: state.fields.reviewer.value.trim(),
          screenReader: state.fields.screenReader.value.trim(),
          browser: state.fields.browser.value.trim(),
          date: state.fields.date.value.trim(),
          checks: state.checks.map(function (entry) {
            return {
              id: entry.check.id,
              wcag: entry.check.wcag,
              question: entry.check.question,
              status: entry.select.value,
              notes: entry.notes.value.trim(),
            };
          }),
          findings: state.findings.map(function (entry) {
            return {
              title: entry.title.value.trim(),
              wcag: entry.wcag.value.trim(),
              impact: entry.impact.value,
              steps: entry.steps.value.trim(),
              evidence: entry.evidence.value.trim(),
            };
          }),
        };
      }),
    };
  }

  form.addEventListener('submit', async function (event) {
    event.preventDefault();
    summary.hidden = true;
    document.getElementById('saved').hidden = true;
    const payload = collect();

    const problems = [];
    built.forEach(function (item, flowIndex) {
      item.state.findings.forEach(function (entry, index) {
        if (!entry.title.value.trim()) {
          problems.push({
            message: 'Enter a title for finding ' + (index + 1) + ' of page ' + (flowIndex + 1) + ', or remove it.',
            field: entry.title.id,
          });
        }
      });
    });

    if (problems.length) {
      A.showProblems(summary, problems);
      return;
    }

    const save = document.getElementById('save');
    save.disabled = true;
    const result = await A.api('/api/scans/' + id + '/manual-review', { method: 'PUT', body: payload });
    save.disabled = false;
    if (result.ok) {
      const saved = document.getElementById('saved');
      saved.hidden = false;
      A.announce('Saved. The report and the estimate were updated.');
      return;
    }

    A.showProblems(summary, [{ message: (result.data && result.data.error) || 'The manual review could not be saved.', field: null }]);
  });

  (async function start() {
    if (!/^[a-f0-9]{32}$/.test(id)) {
      showError('The address does not name a scan.');
      return;
    }

    if (!(await A.requireSession())) {
      return;
    }

    const back = '/scan?id=' + encodeURIComponent(id);
    document.getElementById('back').href = back;
    document.getElementById('saved-link').href = back;

    const result = await A.api('/api/scans/' + id + '/manual-review');
    if (!result.ok || !result.data) {
      showError(result.status === 409
        ? 'The scan is not finished yet. Come back when it is.'
        : 'There is no scan with that id.');
      return;
    }

    review = result.data;
    document.title = 'Manual review: ' + review.name + ' - a11y-poc';
    document.getElementById('manual-title').textContent = 'Manual review: ' + review.name;
    render();
  })();
})();
