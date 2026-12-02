(() => {
    const controls = new WeakMap();
    const nativeValue = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value');

    function eligible(input) {
        if (!(input instanceof HTMLInputElement) || input.type !== 'number' || input.hasAttribute('data-no-group') || controls.has(input)) return false;
        const max = input.getAttribute('max');
        return max === null || max === '' || !Number.isFinite(Number(max)) || Number(max) >= 1000;
    }

    function format(value) {
        const pieces = value.split('.');
        return pieces[0].replace(/\B(?=(\d{3})+(?!\d))/g, '.') + (pieces.length > 1 ? ',' + pieces[1] : '');
    }

    function initialize(input) {
        if (!eligible(input)) return;
        const computed = getComputedStyle(input);
        const display = document.createElement('input');
        display.type = 'text';
        display.inputMode = input.step && input.step !== '1' ? 'decimal' : 'numeric';
        display.autocomplete = 'off';
        display.placeholder = input.placeholder;
        display.setAttribute('aria-label', input.labels?.[0]?.textContent?.trim() || input.getAttribute('aria-label') || input.name || 'Giá trị');
        for (const name of ['width', 'min-width', 'max-width', 'height', 'min-height', 'max-height', 'box-sizing', 'display', 'flex', 'margin', 'padding', 'border', 'border-radius', 'background', 'color', 'font', 'text-align', 'line-height', 'box-shadow']) {
            display.style.setProperty(name, computed.getPropertyValue(name));
        }
        display.style.verticalAlign = computed.verticalAlign;
        input.before(display);
        input.style.setProperty('position', 'absolute', 'important');
        input.style.setProperty('width', '1px', 'important');
        input.style.setProperty('height', '1px', 'important');
        input.style.setProperty('padding', '0', 'important');
        input.style.setProperty('opacity', '0', 'important');
        input.style.setProperty('pointer-events', 'none', 'important');
        input.tabIndex = -1;
        input.setAttribute('aria-hidden', 'true');

        let editing = false;
        function refresh() {
            display.disabled = input.matches(':disabled');
            display.readOnly = input.readOnly;
            display.placeholder = input.placeholder;
            if (!editing) display.value = format(nativeValue.get.call(input));
            display.setAttribute('aria-required', String(input.required));
        }
        controls.set(input, { display, refresh });
        Object.defineProperty(input, 'value', {
            configurable: true,
            get() { return nativeValue.get.call(this); },
            set(value) { nativeValue.set.call(this, value); refresh(); }
        });
        display.addEventListener('input', event => {
            // Application handlers receive the original numeric input event below once.
            event.stopPropagation();
            const old = display.value;
            const cursor = display.selectionStart ?? old.length;
            const count = old.slice(0, cursor).replace(/[^0-9,\-]/g, '').length;
            let cleaned = old.replace(/[^0-9,\-]/g, '');
            const negative = cleaned.startsWith('-');
            cleaned = cleaned.replace(/-/g, '');
            const parts = cleaned.split(',');
            const integer = parts[0];
            const fraction = parts.length > 1 ? parts.slice(1).join('') : null;
            const normalized = (negative ? '-' : '') + integer + (fraction !== null ? '.' + fraction : '');
            editing = true;
            nativeValue.set.call(input, normalized.endsWith('.') ? normalized.slice(0, -1) : normalized);
            input.dispatchEvent(new Event('input', { bubbles: true }));
            editing = false;
            const current = nativeValue.get.call(input);
            const unchanged = current === normalized || (normalized.endsWith('.') && current === normalized.slice(0, -1));
            display.value = unchanged ? format(normalized) : format(current);
            display.setCustomValidity('');
            let pos = 0, seen = 0;
            while (pos < display.value.length && seen < count) {
                if (/[0-9,\-]/.test(display.value[pos])) seen++;
                pos++;
            }
            display.setSelectionRange(pos, pos);
        });
        display.addEventListener('change', event => {
            event.stopPropagation();
            input.dispatchEvent(new Event('change', { bubbles: true }));
        });
        input.addEventListener('focus', () => display.focus());
        input.addEventListener('invalid', event => {
            event.preventDefault();
            display.setCustomValidity(input.validationMessage || 'Vui lòng nhập số hợp lệ.');
            display.reportValidity();
        });
        refresh();
    }

    function scan(root) {
        if (root instanceof HTMLInputElement) initialize(root);
        root.querySelectorAll?.('input[type="number"]').forEach(initialize);
    }
    scan(document);
    document.addEventListener('reset', event => setTimeout(() => {
        event.target.querySelectorAll('input[type="number"]').forEach(input => controls.get(input)?.refresh());
    }, 0), true);
    new MutationObserver(records => {
        for (const record of records) {
            if (record.type === 'attributes') {
                if (record.target instanceof HTMLInputElement) {
                    initialize(record.target);
                    controls.get(record.target)?.refresh();
                } else {
                    record.target.querySelectorAll?.('input[type="number"]').forEach(input => controls.get(input)?.refresh());
                }
            } else record.addedNodes.forEach(scan);
        }
    }).observe(document.body, { subtree: true, childList: true, attributes: true, attributeFilter: ['disabled', 'readonly', 'placeholder', 'max', 'required'] });
})();
