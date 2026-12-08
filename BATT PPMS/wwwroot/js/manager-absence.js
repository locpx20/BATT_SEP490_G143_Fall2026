(() => {
    const dialog = document.getElementById('manager-absence-dialog');
    if (!dialog) return;

    const cards = [...dialog.querySelectorAll('[data-manager-absence-card]')];
    const emptyMessage = dialog.querySelector('[data-manager-absence-empty]');
    const title = document.getElementById('manager-absence-title');
    const defaultTitle = title?.textContent?.trim() ?? 'Duyệt báo nghỉ';

    document.addEventListener('click', event => {
        const trigger = event.target.closest('[data-open-manager-absence]');
        if (!trigger) return;

        const date = trigger.dataset.absenceDate;
        const shift = trigger.dataset.absenceShift;
        let visibleCount = 0;
        for (const card of cards) {
            const matches = card.dataset.absenceDate === date && card.dataset.absenceShift === shift;
            card.hidden = !matches;
            if (matches) visibleCount++;
        }

        if (title) title.textContent = `${defaultTitle} · ${shift}`;
        if (emptyMessage) emptyMessage.hidden = visibleCount > 0;
        dialog.showModal();
    });

    dialog.querySelector('[data-close-manager-absence]')?.addEventListener('click', () => dialog.close());
    dialog.addEventListener('click', event => {
        if (event.target === dialog) dialog.close();
    });
})();
