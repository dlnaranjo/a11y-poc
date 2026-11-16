/* Shared helpers of the web interface. No libraries, no inline script: the page security policy only allows scripts from this origin. */
(function () {
  'use strict';

  /** Calls the API of this same origin. The session cookie travels on its own; the header tells the server this comes from the interface. */
  async function api(path, options) {
    options = options || {};
    const headers = Object.assign({ 'X-A11y-Client': 'ui' }, options.headers || {});
    let body = options.body;
    if (body !== undefined && typeof body !== 'string') {
      body = JSON.stringify(body);
      headers['Content-Type'] = 'application/json';
    }

    const response = await fetch(path, Object.assign({}, options, { headers: headers, body: body, credentials: 'same-origin' }));
    let data = null;
    if ((response.headers.get('Content-Type') || '').indexOf('json') >= 0) {
      try {
        data = await response.json();
      } catch (error) {
        data = null;
      }
    }

    return { ok: response.ok, status: response.status, data: data };
  }

  /** Says something to screen reader users through the polite live region of the page, without moving focus. */
  function announce(message) {
    const region = document.getElementById('status');
    if (!region) {
      return;
    }

    region.textContent = '';
    window.setTimeout(function () {
      region.textContent = message;
    }, 60);
  }

  function append(node, child) {
    if (child === null || child === undefined || child === false) {
      return;
    }

    if (Array.isArray(child)) {
      child.forEach(function (item) {
        append(node, item);
      });
    } else if (typeof child === 'string' || typeof child === 'number') {
      node.appendChild(document.createTextNode(String(child)));
    } else {
      node.appendChild(child);
    }
  }

  /** Builds an element. Text always goes in as text, never as HTML, so nothing from a scanned site can become markup. */
  function h(tag, attributes) {
    const node = document.createElement(tag);
    const props = attributes || {};
    Object.keys(props).forEach(function (name) {
      const value = props[name];
      if (value === false || value === null || value === undefined) {
        return;
      }

      if (name === 'class') {
        node.className = value;
      } else if (name === 'text') {
        node.textContent = value;
      } else if (name.indexOf('on') === 0 && typeof value === 'function') {
        node.addEventListener(name.slice(2), value);
      } else {
        node.setAttribute(name, value === true ? '' : String(value));
      }
    });

    for (let index = 2; index < arguments.length; index++) {
      append(node, arguments[index]);
    }

    return node;
  }

  function clear(node) {
    while (node.firstChild) {
      node.removeChild(node.firstChild);
    }
  }

  /** Pages other than the first need a session: without one, go to the sign in page. */
  async function requireSession() {
    const result = await api('/api/session');
    if (!result.data || !result.data.signedIn) {
      window.location.href = '/';
      return false;
    }

    wireSignOut();
    return true;
  }

  function wireSignOut() {
    const button = document.getElementById('sign-out');
    if (!button || button.dataset.wired) {
      return;
    }

    button.dataset.wired = 'true';
    button.hidden = false;
    button.addEventListener('click', async function () {
      await api('/api/session', { method: 'DELETE' });
      window.location.href = '/';
    });
  }

  function formatDate(iso) {
    if (!iso) {
      return 'not yet';
    }

    const date = new Date(iso);
    return isNaN(date.getTime()) ? String(iso) : date.toLocaleString();
  }

  function hours(value) {
    return Number(value).toFixed(1);
  }

  function money(value) {
    return Number(value).toFixed(2);
  }

  function sentenceCase(text) {
    return text ? text.charAt(0).toUpperCase() + text.slice(1) : '';
  }

  /** "1 rule", "2 rules": a screen reader reads "1 rules" aloud, so the word follows the number. */
  function plural(count, word) {
    return count + ' ' + word + (count === 1 ? '' : 's');
  }

  /** The error summary pattern: a list of problems with links to the fields, announced and focused. */
  function showProblems(summary, problems) {
    const list = summary.querySelector('ul');
    clear(list);
    problems.forEach(function (problem) {
      const item = h('li');
      if (problem.field) {
        const link = h('a', { href: '#' + problem.field, text: problem.message });
        link.addEventListener('click', function (event) {
          event.preventDefault();
          const field = document.getElementById(problem.field);
          if (field) {
            field.focus();
          }
        });
        item.appendChild(link);
      } else {
        item.textContent = problem.message;
      }

      list.appendChild(item);
    });

    summary.hidden = false;
    summary.focus();
  }

  window.A11y = {
    api: api,
    announce: announce,
    h: h,
    clear: clear,
    requireSession: requireSession,
    wireSignOut: wireSignOut,
    formatDate: formatDate,
    hours: hours,
    money: money,
    sentenceCase: sentenceCase,
    plural: plural,
    showProblems: showProblems,
  };
})();
