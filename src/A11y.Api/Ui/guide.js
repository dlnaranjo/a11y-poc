/* The manual test guide: the criteria of a WCAG version and level, how to test each by hand, and how much of each the engine can decide. */
(function () {
  'use strict';

  const A = window.A11y;
  const h = A.h;
  const version = document.getElementById('guide-version');
  const level = document.getElementById('guide-level');
  const filter = document.getElementById('guide-filter');
  const list = document.getElementById('criteria');
  let data = null;
  let first = true;

  function showError(message) {
    const error = document.getElementById('guide-error');
    error.textContent = message;
    error.hidden = false;
  }

  function fromAddress() {
    const params = new URLSearchParams(window.location.search);
    const wantedVersion = params.get('version');
    const wantedLevel = (params.get('level') || '').toUpperCase();
    if (wantedVersion && Array.prototype.some.call(version.options, function (option) { return option.value === wantedVersion; })) {
      version.value = wantedVersion;
    }

    if (wantedLevel && Array.prototype.some.call(level.options, function (option) { return option.value === wantedLevel; })) {
      level.value = wantedLevel;
    }
  }

  async function load() {
    const result = await A.api('/api/guide?version=' + encodeURIComponent(version.value) + '&level=' + encodeURIComponent(level.value));
    if (result.status === 401) {
      window.location.href = '/';
      return;
    }

    if (!result.ok || !result.data) {
      showError((result.data && result.data.error) || 'The guide could not be loaded.');
      return;
    }

    document.getElementById('guide-error').hidden = true;
    data = result.data;
    render();
  }

  function visible(criterion) {
    if (filter.value === 'manual') {
      return !criterion.automatic;
    }

    return filter.value === 'automatic' ? criterion.automatic : true;
  }

  /** "1 criterion", "2 criteria": the number comes before the word, so a screen reader never says "1 criteria". */
  function criteriaCount(count) {
    return count === 1 ? '1 criterion' : count + ' criteria';
  }

  function renderCoverage() {
    const target = 'WCAG ' + data.target.version + ' level ' + data.target.level;
    document.getElementById('coverage-summary').textContent =
      target + ' has ' + data.officialCriteria + ' success criteria. The engine has at least one automatic rule for ' + data.withAutomaticRule +
      ' of the ' + data.inGuide + ' written in this guide, and ' + data.byHandOnly + ' can only be checked by hand.';

    const names = {
      engine: 'The engine decides most of it',
      partial: 'The engine only checks that something exists',
      exploration: 'No automatic rule, but a tool that explores the page could check it',
      judgment: 'No automatic rule, needs a person\'s judgment',
      multipage: 'No automatic rule, needs several pages or a whole process',
    };
    const items = document.getElementById('coverage-list');
    A.clear(items);
    Object.keys(names).forEach(function (key) {
      items.appendChild(h('li', { text: names[key] + ': ' + criteriaCount(data.byCoverage[key] || 0) + '.' }));
    });

    const note = document.getElementById('aaa-note');
    note.hidden = data.notInGuide === 0;
    note.textContent = data.notInGuide === 0 ? '' :
      data.notInGuide + ' criteria of ' + target + ' are not written in this guide yet (the AAA ones). The engine has only three AAA rules.';

    document.getElementById('evidence').textContent = data.evidence;
    document.getElementById('coverage').hidden = false;
    document.getElementById('evidence-section').hidden = false;
  }

  function renderCriterion(criterion) {
    const slug = 'c-' + criterion.id.replace(/\./g, '-');
    const removed = criterion.removedIn ? ' This criterion was removed in WCAG ' + criterion.removedIn + '.' : '';
    return h('article', { class: 'criterion', 'aria-labelledby': slug },
      h('h3', { id: slug, text: criterion.id + ' ' + criterion.name + ' (level ' + criterion.level + ', WCAG ' + criterion.since + ')' }),
      h('p', { class: 'hint', text: criterion.guideline + '. ' + criterion.principle + '. Where to test it: ' + scopeText(criterion.scope) + '.' }),
      h('p', null, h('strong', { text: 'Automatic coverage: ' }), criterion.coverageLabel + '.' + removed),
      h('p', { text: criterion.intent }),
      h('h4', { text: 'How to test' }),
      h('ol', null, criterion.howToTest.map(function (step) { return h('li', { text: step }); })),
      h('p', null, h('strong', { text: 'Tools: ' }), criterion.tools.join('; ') + '.'),
      h('p', null, h('strong', { text: 'It passes when: ' }), criterion.passWhen),
      h('p', null, h('strong', { text: 'It fails when: ' }), criterion.failWhen));
  }

  function scopeText(scope) {
    return { page: 'one page at a time', flow: 'a process with several steps', site: 'several pages compared' }[scope] || scope;
  }

  function render() {
    renderCoverage();
    A.clear(list);
    const shown = data.criteria.filter(visible);
    shown.forEach(function (criterion) {
      list.appendChild(renderCriterion(criterion));
    });

    const text = 'Showing ' + shown.length + ' of ' + data.criteria.length + ' criteria for WCAG ' + data.target.version + ' level ' + data.target.level + '.';
    document.getElementById('criteria-count').textContent = text;
    if (!first) {
      A.announce(text);
    }

    first = false;
  }

  version.addEventListener('change', load);
  level.addEventListener('change', load);
  filter.addEventListener('change', function () {
    if (data) {
      render();
    }
  });

  (async function start() {
    if (await A.requireSession()) {
      fromAddress();
      await load();
    }
  })();
})();
