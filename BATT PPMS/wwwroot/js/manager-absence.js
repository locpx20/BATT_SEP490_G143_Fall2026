(() => {
    const dialog = document.getElementById('manager-absence-dialog');
    if (!dialog) return;

    document.addEventListener('click', event => {
        const trigger = event.target.closest('[data-open-manager-absence]');
        if (!trigger) return;
        dialog.showModal();
    });

    dialog.querySelector('[data-close-manager-absence]')?.addEventListener('click', () => dialog.close());
    dialog.addEventListener('click', event => {
        if (event.target === dialog) dialog.close();
    });

    dialog.querySelectorAll('.absence-review-form').forEach(form => {
        const reason = form.querySelector('[name="rejectionReason"]');
        const error = form.querySelector('[data-rejection-error]');
        if (!reason || !error) return;

        form.addEventListener('submit', event => {
            if (event.submitter?.value !== 'Rejected' || reason.value.trim()) return;
            event.preventDefault();
            error.hidden = false;
            reason.setAttribute('aria-invalid', 'true');
            reason.focus();
        });

        reason.addEventListener('input', () => {
            if (!reason.value.trim()) return;
            error.hidden = true;
            reason.removeAttribute('aria-invalid');
        });
    });
})();
