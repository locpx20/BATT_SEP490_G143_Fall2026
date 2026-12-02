(() => {
    const wrap = document.getElementById('battNotifWrap');
    const trigger = document.getElementById('battNotifTrigger');
    const panel = document.getElementById('battNotifPanel');
    const list = document.getElementById('battNotifList');
    const badge = document.getElementById('battNotifBadge');
    const icon = document.getElementById('battNotifIcon');
    const countPill = document.getElementById('battNotifCountPill');
    const markAllBtn = document.getElementById('battNotifMarkAllBtn');
    if (!wrap || !trigger || !panel || !list) return;

    function getToken() {
        const input = wrap.querySelector('input[name="__RequestVerificationToken"]');
        return input ? input.value : '';
    }

    function updateUnreadUI(count) {
        const n = Math.max(0, Number(count) || 0);
        if (badge) {
            badge.textContent = n > 99 ? '99+' : String(n);
            badge.classList.toggle('is-hidden', n <= 0);
        }
        if (icon) {
            icon.className = n > 0 ? 'bi bi-bell-fill' : 'bi bi-bell';
        }
        if (countPill) {
            countPill.textContent = n + ' mới';
            countPill.classList.toggle('is-hidden', n <= 0);
        }
        if (markAllBtn) {
            markAllBtn.classList.toggle('is-hidden', n <= 0);
        }
    }

    function renderItems(items) {
        list.replaceChildren();
        if (!Array.isArray(items) || items.length === 0) {
            const empty = document.createElement('div');
            empty.className = 'batt-notif-empty';
            const iEl = document.createElement('i');
            iEl.className = 'bi bi-bell-slash';
            iEl.setAttribute('aria-hidden', 'true');
            const text = document.createElement('div');
            text.textContent = 'Không có thông báo mới.';
            empty.append(iEl, text);
            list.append(empty);
            return;
        }

        items.forEach(item => {
            const a = document.createElement('a');
            a.className = 'batt-notif-item' + (item.isRead ? '' : ' is-unread');
            a.href = item.url || 'javascript:void(0)';
            a.dataset.notifId = String(item.id);
            a.dataset.notifUrl = item.url || '';
            a.dataset.notifRead = item.isRead ? 'true' : 'false';

            const dot = document.createElement('span');
            dot.className = 'batt-notif-dot';
            dot.setAttribute('aria-hidden', 'true');

            const body = document.createElement('div');
            body.className = 'batt-notif-body';

            const title = document.createElement('div');
            title.className = 'batt-notif-title';
            title.textContent = item.title || '';

            const msg = document.createElement('div');
            msg.className = 'batt-notif-msg';
            msg.textContent = item.message || '';

            const time = document.createElement('div');
            time.className = 'batt-notif-time';
            time.textContent = item.time || '';

            body.append(title, msg, time);
            a.append(dot, body);
            list.append(a);
        });
    }

    async function refreshFromServer() {
        try {
            const res = await fetch('/Notifications?handler=List', {
                credentials: 'same-origin',
                cache: 'no-store',
                headers: { Accept: 'application/json' }
            });
            if (!res.ok) return;
            const data = await res.json();
            updateUnreadUI(data.unreadCount);
            renderItems(data.items);
        } catch {
            // Giữ nguyên danh sách render sẵn từ server nếu lỗi mạng tạm thời
        }
    }

    function openPanel() {
        panel.hidden = false;
        trigger.setAttribute('aria-expanded', 'true');
        refreshFromServer();
    }

    function closePanel() {
        panel.hidden = true;
        trigger.setAttribute('aria-expanded', 'false');
    }

    trigger.addEventListener('click', (e) => {
        e.stopPropagation();
        if (panel.hidden) openPanel();
        else closePanel();
    });

    list.addEventListener('click', async (e) => {
        const link = e.target.closest('.batt-notif-item');
        if (!link) return;
        const id = link.dataset.notifId;
        const url = link.dataset.notifUrl || '';
        const alreadyRead = link.dataset.notifRead === 'true';

        if (!alreadyRead && id) {
            e.preventDefault();
            link.remove();
            if (!list.querySelector('.batt-notif-item')) {
                renderItems([]);
            }
            try {
                const res = await fetch('/Notifications?handler=MarkRead&id=' + encodeURIComponent(id), {
                    method: 'POST',
                    credentials: 'same-origin',
                    headers: { RequestVerificationToken: getToken() }
                });
                if (res.ok) {
                    const data = await res.json();
                    updateUnreadUI(data.unreadCount);
                }
            } catch { /* ignore */ }
            if (url && url.startsWith('/')) {
                window.location.href = url;
            }
        } else if (!url) {
            e.preventDefault();
        }
    });

    if (markAllBtn) {
        markAllBtn.addEventListener('click', async () => {
            try {
                const res = await fetch('/Notifications?handler=MarkAllRead', {
                    method: 'POST',
                    credentials: 'same-origin',
                    headers: { RequestVerificationToken: getToken() }
                });
                if (res.ok) {
                    updateUnreadUI(0);
                    renderItems([]);
                }
            } catch { /* ignore */ }
        });
    }

    document.addEventListener('click', (e) => {
        if (!panel.hidden && !wrap.contains(e.target)) {
            closePanel();
        }
    });

    document.addEventListener('keydown', (e) => {
        if (e.key === 'Escape' && !panel.hidden) {
            closePanel();
            trigger.focus();
        }
    });
})();

