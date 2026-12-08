(() => {
    const dialog = document.getElementById('staff-absence-dialog');
    if (!dialog) return;

    const content = dialog.querySelector('[data-staff-absence-content]');
    let trigger = null;

    function localizeFormValidation(form) {
        const stoppedAt = form.querySelector('[name="stoppedAt"]');
        const reason = form.querySelector('[name="reason"]');
        if (!stoppedAt || !reason) return;

        const update = field => {
            field.setCustomValidity('');
            if (field.validity.valueMissing) {
                field.setCustomValidity(field === stoppedAt
                    ? 'Vui lòng nhập thời điểm dừng làm.'
                    : 'Vui lòng nhập lý do báo nghỉ.');
            } else if (field === stoppedAt && field.validity.rangeOverflow) {
                const latest = new Date(field.max);
                const latestText = new Intl.DateTimeFormat('vi-VN', {
                    day: '2-digit', month: '2-digit', year: 'numeric',
                    hour: '2-digit', minute: '2-digit', hourCycle: 'h23'
                }).format(latest);
                field.setCustomValidity(`Thời điểm dừng làm không được sau ${latestText}.`);
            } else if (field === reason && field.validity.tooLong) {
                field.setCustomValidity('Lý do báo nghỉ không được vượt quá 1.000 ký tự.');
            }
        };

        [stoppedAt, reason].forEach(field => {
            update(field);
            field.addEventListener('input', () => update(field));
            field.addEventListener('change', () => update(field));
        });
        form.addEventListener('submit', () => [stoppedAt, reason].forEach(update));
    }

    dialog.querySelector('[data-close-staff-absence]')?.addEventListener('click', () => dialog.close());
    dialog.addEventListener('close', () => trigger?.focus({ preventScroll: true }));

    document.addEventListener('click', async event => {
        const link = event.target.closest('a[data-open-staff-absence]');
        if (!link || event.defaultPrevented || event.button !== 0
            || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;

        event.preventDefault();
        trigger = link;
        content.textContent = 'Đang tải phiếu báo nghỉ...';
        dialog.showModal();
        try {
            const response = await fetch(link.href, { cache: 'no-store' });
            if (!response.ok || response.redirected) throw new Error();
            content.innerHTML = await response.text();
            const form = content.querySelector('.staff-absence-form');
            if (form) localizeFormValidation(form);
            content.querySelector('input[type="datetime-local"]')?.focus();
        } catch {
            content.textContent = 'Không tải được phiếu báo nghỉ. Vui lòng thử lại.';
        }
    });
})();
