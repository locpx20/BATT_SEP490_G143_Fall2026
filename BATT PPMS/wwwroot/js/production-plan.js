(() => {
    const updateNotice = document.querySelector('[data-labor-update-notice]');
    if (updateNotice) {
        window.setTimeout(() => {
            updateNotice.classList.add('is-expiring');
            window.setTimeout(() => updateNotice.remove(), 220);
        }, 10000);
    }

    function initializePlanForm(form) {
    if (!form) return;

    const date = form.querySelector('[data-plan-date]');
    const shifts = [...form.querySelectorAll('[data-plan-shift]')];
    const save = form.querySelector('button[type="submit"]');
    const lookupError = form.querySelector('[data-plan-lookup-error]');
    const contextMessage = form.querySelector('[data-plan-context-message]');
    const contextContent = form.querySelector('[data-plan-context-content]');
    const contextTotalKg = form.querySelector('[data-plan-total-kg]');
    const contextMachines = form.querySelector('[data-plan-machines]');
    const quantityFormat = new Intl.NumberFormat('vi-VN', { maximumFractionDigits: 2 });
    let totalRawMaterialKg = null;
    let hasStockKgData = false;
    let expectedByShift = {};
    let contextRequest;
    function contextRow(list, name, value, description, state) {
        const row = document.createElement('li');
        const info = document.createElement('div');
        const title = document.createElement('strong');
        title.textContent = name;
        info.append(title);
        if (description) {
            const detail = document.createElement('small');
            detail.textContent = description;
            info.append(detail);
        }
        const badge = document.createElement('span');
        badge.className = state ? `labor-context-state ${state}` : 'labor-context-quantity';
        badge.textContent = value;
        row.append(info, badge);
        list.append(row);
    }
    async function loadPlanContext() {
        if (!form.dataset.planContextUrl || !contextMessage || !contextContent) return;
        contextRequest?.abort();
        const request = new AbortController();
        contextRequest = request;
        contextMessage.hidden = true;
        contextContent.hidden = true;
        try {
            const url = new URL(form.dataset.planContextUrl, location.href);
            if (date?.value) url.searchParams.set('date', date.value);
            if (form.dataset.editShift) url.searchParams.set('excludeShift', form.dataset.editShift);
            const response = await fetch(url, { cache: 'no-store', signal: request.signal });
            if (!response.ok || response.redirected) throw new Error();
            const data = await response.json();
            if (!Array.isArray(data.stages)) throw new Error();
            totalRawMaterialKg = data.totalKg == null ? 0 : Number(data.totalKg);
            hasStockKgData = data.totalKg != null;
            expectedByShift = data.expectedByShift || data.ExpectedByShift || {};
            contextTotalKg.textContent = data.totalKg == null ? 'Chưa có dữ liệu kg' : `${quantityFormat.format(data.totalKg)} kg`;
            contextMachines.replaceChildren();
            for (const stage of data.stages) {
                if (!stage.machines.length) {
                    contextRow(contextMachines, stage.name, 'Chưa có dữ liệu', null, 'is-unknown');
                    continue;
                }
                for (const machine of stage.machines) {
                    contextRow(contextMachines, stage.name, machine.status, null,
                        machine.stopped ? 'is-stopped' : machine.status === 'Cần bảo trì' || machine.repair ? 'is-warning' : 'is-active');
                }
            }
            contextContent.hidden = false;
            refreshMaterialLimits();
        } catch (error) {
            if (error.name === 'AbortError') return;
            totalRawMaterialKg = null;
            hasStockKgData = false;
            expectedByShift = {};
            refreshMaterialLimits();
            contextMessage.textContent = 'Không tải được tồn kho và tình trạng máy. Vui lòng mở lại phiếu để thử lại.';
            contextMessage.hidden = false;
        }
    }
    function refreshMaterialLimits() {
        const order = ['Ca 1', 'Ca 2', 'Ca 3'];
        const sections = new Map(shifts.map(section => [section.dataset.planShift, section]));
        const expectedFor = shiftName => {
            const section = sections.get(shiftName);
            const plannedKg = Number(Object.entries(expectedByShift)
                .find(([name]) => name.localeCompare(shiftName, 'vi', { sensitivity: 'base' }) === 0)?.[1]) || 0;
            if (!section) return plannedKg;
            const mode = section.querySelector('[data-plan-mode]');
            const input = section.querySelector('[data-plan-material]');
            if (plannedKg > 0 && (input?.disabled || !mode?.value)) return plannedKg;
            if (mode?.value === 'Off' || mode?.value === 'Skip') return 0;
            if (input?.disabled) return plannedKg;
            const entered = input?.valueAsNumber;
            return Number.isFinite(entered) && entered > 0 ? entered : 0;
        };
        for (const section of shifts) {
            const shiftName = section.dataset.planShift;
            const input = section.querySelector('[data-plan-material]');
            const note = section.querySelector('[data-plan-available]');
            if (!input) continue;
            if (totalRawMaterialKg == null) {
                note.textContent = 'Nguyên liệu khả dụng cho ca này: chưa tải được dữ liệu';
                input.setCustomValidity('');
                continue;
            }
            const currentIndex = order.indexOf(shiftName);
            const usedBefore = order.slice(0, Math.max(0, currentIndex))
                .reduce((sum, priorShift) => sum + expectedFor(priorShift), 0);
            const capacityKg = Math.max(0, totalRawMaterialKg - usedBefore);
            note.textContent = !hasStockKgData
                ? 'Khả dụng sau dự kiến các ca trước: chưa có dữ liệu tồn kho kg'
                : `Khả dụng sau dự kiến các ca trước: ${quantityFormat.format(capacityKg)} kg`;
            input.max = capacityKg.toFixed(2);
            const mode = section.querySelector('[data-plan-mode]');
            const enteredKg = input.valueAsNumber;
            const hasQuantity = Number.isFinite(enteredKg) && enteredKg > 0;
            const isPlannedWork = mode?.value === 'Work' && !input.disabled;
            input.setCustomValidity(isPlannedWork && hasQuantity && enteredKg > capacityKg
                ? 'Số nguyên liệu dự kiến vượt quá lượng khả dụng của ca này.' : '');
        }
    }
    function updateShift(shift) {
        const mode = shift.querySelector('[data-plan-mode]');
        const fields = shift.querySelector('[data-plan-fields]');
        const note = shift.querySelector('[data-plan-note]');
        const off = mode.querySelector('option[value="Off"]');
        if (off) {
            off.disabled = date.value < form.dataset.today;
            if (off.disabled && mode.value === 'Off') mode.value = mode.options[0].value;
        }
        const working = !mode.disabled && mode.value === 'Work';
        const scheduled = !mode.disabled && (working || mode.value === 'Off');
        shift.dataset.mode = mode.disabled ? '' : mode.value;
        if (fields) {
            fields.hidden = fields.disabled = !working;
            fields.querySelectorAll('[data-plan-quantity]').forEach(input => input.required = working);
        }
        note.hidden = note.disabled = !scheduled;
    }

    function setScheduledShifts(scheduled, expired) {
        const canEdit = date.value >= form.dataset.today;
        const occupiedNames = new Set(scheduled.map(name => name.toLowerCase()));
        const expiredNames = new Set(expired.map(name => name.toLowerCase()));
        let hasAvailableShift = false;
        for (const shift of shifts) {
            const name = shift.dataset.planShift.toLowerCase();
            const occupied = occupiedNames.has(name);
            const isExpired = expiredNames.has(name) && !occupied;
            hasAvailableShift ||= !occupied && !isExpired;
            const mode = shift.querySelector('[data-plan-mode]');
            shift.querySelector('[data-plan-choice]').hidden = occupied || isExpired;
            shift.querySelector('[data-plan-existing]').hidden = !occupied && !isExpired;
            const editLink = shift.querySelector('[data-plan-edit]');
            editLink.hidden = !canEdit || !occupied;
            if (date.value) {
                const editUrl = new URL(editLink.href, location.href);
                editUrl.searchParams.set('PlanDate', date.value);
                editLink.href = editUrl.toString();
            }
            shift.querySelector('[data-plan-readonly]').hidden = canEdit || !occupied;
            shift.querySelector('[data-plan-expired]').hidden = !isExpired;
            mode.disabled = occupied || isExpired;
            if (occupied || isExpired) mode.value = '';
            updateShift(shift);
        }
        refreshMaterialLimits();
        save.disabled = !hasAvailableShift;
    }

    let lookup;
    async function loadScheduledShifts(keepCurrentState = false) {
        lookup?.abort();
        lookupError.hidden = true;
        if (!keepCurrentState) {
            save.disabled = true;
            for (const shift of shifts) {
                shift.querySelector('[data-plan-choice]').hidden = true;
                shift.querySelector('[data-plan-existing]').hidden = true;
                shift.querySelector('[data-plan-expired]').hidden = true;
                shift.querySelector('[data-plan-mode]').disabled = true;
                updateShift(shift);
            }
        }
        if (!date.value || !date.validity.valid) return;

        const request = new AbortController();
        lookup = request;
        const url = new URL(form.dataset.scheduledUrl, location.href);
        url.searchParams.set('date', date.value);
        try {
            const response = await fetch(url, { cache: 'no-store', signal: request.signal });
            if (!response.ok || response.redirected) throw new Error();
            const availability = await response.json();
            if (!Array.isArray(availability.scheduled) || !Array.isArray(availability.expired)) throw new Error();
            if (!request.signal.aborted) setScheduledShifts(availability.scheduled, availability.expired);
        } catch {
            if (!request.signal.aborted) lookupError.hidden = false;
        }
    }

    shifts.forEach(shift => {
        shift.querySelector('[data-plan-mode]').addEventListener('change', () => {
            updateShift(shift);
            refreshMaterialLimits();
            updateWorkerWarnings();
        });
        const material = shift.querySelector('[data-plan-material]');
        const finished = shift.querySelector('[data-plan-finished]');
        if (material && finished) {
            const calculate = () => {
                material.setCustomValidity('');
                const kg = material.valueAsNumber;
                finished.value = Number.isFinite(kg) && kg > 0
                    ? (Math.round(kg * 4 / 9 * 100) / 100).toFixed(2) : '';
                refreshMaterialLimits();
            };
            material.addEventListener('input', calculate);
            material.addEventListener('invalid', () => {
                material.setCustomValidity('');
                const validity = material.validity;
                material.setCustomValidity(validity.valueMissing ? 'Vui lòng nhập nguyên liệu tiêu thụ dự kiến.'
                    : validity.rangeUnderflow ? 'Khối lượng nguyên liệu phải lớn hơn 0 kg.'
                    : validity.rangeOverflow ? 'Khối lượng nguyên liệu vượt quá lượng còn khả dụng trong kho.'
                    : validity.stepMismatch ? 'Khối lượng nguyên liệu có tối đa 2 chữ số thập phân.'
                    : 'Vui lòng nhập khối lượng nguyên liệu hợp lệ.');
            });
            calculate();
        }
    });
    if (date) {
        date.addEventListener('change', loadPlanContext);
        date.addEventListener('change', () => shifts.forEach(updateShift));
    }
    if (form.dataset.scheduledUrl) {
        date.addEventListener('change', loadScheduledShifts);
        window.setInterval(() => {
            if (form.closest('dialog')?.open) loadScheduledShifts(true);
        }, 15000);
    }
    shifts.forEach(updateShift);

    const pickers = [...form.querySelectorAll('[data-staff-picker]')];
    let workerSchedule = [];
    let workerRequest;
    function updateWorkerWarnings() {
        const chosen = [...form.querySelectorAll('[data-staff-picker] input:checked')]
            .filter(input => !input.closest('fieldset')?.disabled);
        pickers.forEach(picker => {
            const shift = picker.closest('[data-plan-shift]')?.dataset.planShift;
            const stage = picker.closest('.labor-stage-row')?.dataset.stageMachine;
            picker.querySelectorAll('input[type="checkbox"]').forEach(input => {
                const messages = new Set();
                const relevant = workerSchedule.filter(row => String(row.staffId) === input.value);
                const sameDay = relevant.filter(row => row.date === date.value);
                const workerShifts = new Set(sameDay
                    .filter(row => !form.dataset.editShift || row.shift !== form.dataset.editShift)
                    .map(row => row.shift));
                const selectedWorkerInputs = chosen.filter(other => other.value === input.value);
                selectedWorkerInputs
                    .filter(other => other !== input && other.closest('[data-plan-shift]').dataset.planShift !== shift)
                    .forEach(other => workerShifts.add(other.closest('[data-plan-shift]').dataset.planShift));
                const option = input.closest('.plan-staff-option');
                const alreadyInThisShift = sameDay.some(row => row.shift === shift)
                    || selectedWorkerInputs.some(other => other !== input
                        && other.closest('[data-plan-shift]').dataset.planShift === shift);
                const prevDayShifts = new Set(relevant.filter(row => row.date < date.value).map(row => row.shift));
                const nextDayCa1 = relevant.some(row => row.date > date.value && row.shift === 'Ca 1');
                const maxShiftsReached = workerShifts.size >= 2 && !alreadyInThisShift;
                const mustRestCa1 = shift === 'Ca 1' && prevDayShifts.size >= 2;
                const blocksNextDayCa1 = workerShifts.size >= 1 && !alreadyInThisShift && nextDayCa1;
                const isBlocked = maxShiftsReached || mustRestCa1 || blocksNextDayCa1;
                input.disabled = isBlocked;
                if (isBlocked && input.checked) {
                    input.checked = false;
                    refresh(picker);
                }
                option.classList.toggle('is-shift-limit', isBlocked);
                if (maxShiftsReached) messages.add('Đã đủ 2 ca trong ngày, không thể chọn thêm ca này.');
                if (mustRestCa1) messages.add('Đã làm đủ 2 ca ngày hôm trước, phải nghỉ Ca 1 hôm nay (không thể chọn).');
                if (blocksNextDayCa1) messages.add('Đã có lịch Ca 1 ngày mai, không thể phân công đủ 2 ca hôm nay.');
                const assignedElsewhere = sameDay.filter(row => row.shift !== shift
                    || row.stage?.toLocaleLowerCase('vi') !== stage?.toLocaleLowerCase('vi'));
                if (assignedElsewhere.length) {
                    const stagesByShift = new Map();
                    for (const assignment of assignedElsewhere) {
                        if (!stagesByShift.has(assignment.shift)) stagesByShift.set(assignment.shift, new Set());
                        stagesByShift.get(assignment.shift).add(assignment.stage || 'Chưa rõ công đoạn');
                    }
                    const details = [...stagesByShift]
                        .map(([assignedShift, stages]) => `${assignedShift}: ${[...stages].join(', ')}`);
                    messages.add(`${input.dataset.workerName} đã được phân công ${assignedElsewhere.length} lần ở ${details.join('; ')}`);
                }
                if (shift === 'Ca 1' && relevant.some(row => row.date < date.value && row.shift === 'Ca 3'))
                    messages.add('Đã phân công ca 3 ngày trước, kết thúc lúc 06:00');
                if (shift === 'Ca 3' && relevant.some(row => row.date > date.value && row.shift === 'Ca 1'))
                    messages.add('Đã phân công ca 1 ngày sau, bắt đầu lúc 06:00');
                const selectedElsewhere = selectedWorkerInputs.filter(other => other !== input);
                if (selectedElsewhere.length) {
                    const details = [...new Set(selectedElsewhere.map(other => {
                        const selectedShift = other.closest('[data-plan-shift]').dataset.planShift;
                        const selectedStage = other.closest('.labor-stage-row').querySelector('strong').textContent.trim();
                        return `${selectedShift} – ${selectedStage}`;
                    }))];
                    messages.add(`Đã Phân ${selectedElsewhere.length} công đoạn: ${details.join(', ')}`);
                }
                const warning = input.closest('label').querySelector('[data-worker-warning]');
                warning.textContent = [...messages].join(' · ');
                warning.hidden = messages.size === 0;
            });
        });
    }
    async function loadWorkerSchedule() {
        workerRequest?.abort();
        workerSchedule = [];
        updateWorkerWarnings();
        if (!date.value || !date.validity.valid) return;
        const request = new AbortController();
        workerRequest = request;
        const url = new URL(form.dataset.workerScheduleUrl, location.href);
        url.searchParams.set('date', date.value);
        const errors = form.querySelectorAll('[data-worker-schedule-error]');
        errors.forEach(error => error.hidden = true);
        try {
            const response = await fetch(url, { cache: 'no-store', signal: request.signal });
            if (!response.ok || response.redirected) throw new Error();
            const rows = await response.json();
            if (!Array.isArray(rows)) throw new Error();
            workerSchedule = rows;
            updateWorkerWarnings();
        } catch (error) {
            if (error.name !== 'AbortError') errors.forEach(message => message.hidden = false);
        }
    }
    const initialSchedule = form.querySelector('[data-worker-schedule-initial]');
    if (initialSchedule) {
        try {
            const rows = JSON.parse(initialSchedule.textContent);
            if (!Array.isArray(rows)) throw new Error('Invalid worker schedule');
            workerSchedule = rows;
            updateWorkerWarnings();
        } catch (error) {
            console.error('Không thể hiển thị lịch công nhân:', error);
            loadWorkerSchedule();
        }
    } else {
        date.addEventListener('change', loadWorkerSchedule);
        loadWorkerSchedule();
    }
    function refresh(picker) {
        const inputs = [...picker.querySelectorAll('input[type="checkbox"]')];
        const selected = inputs.filter(input => input.checked);
        const caption = picker.querySelector('[data-staff-caption]');
        caption.textContent = selected.length ? selected.map(input => input.dataset.workerName).join(', ') : 'Chọn công nhân';
        caption.title = caption.textContent;
        const count = picker.querySelector('[data-staff-count]');
        count.textContent = selected.length;
        count.hidden = !selected.length;
        if (inputs[0]) inputs[0].setCustomValidity(picker.dataset.staffRequired === 'true' && !selected.length
            ? 'Chọn ít nhất một công nhân cho công đoạn băm nguyên liệu.' : '');
    }
    pickers.forEach(picker => {
        refresh(picker);
        picker.addEventListener('change', event => {
            const changed = event.target;
            updateWorkerWarnings();
            if (changed.matches('input[type="checkbox"]') && changed.checked && changed.disabled) {
                changed.checked = false;
                refresh(picker);
            }
            refresh(picker);
            updateWorkerWarnings();
        });
        picker.querySelectorAll('input').forEach(input => input.addEventListener('invalid', () => { picker.open = true; }));
    });
    document.addEventListener('click', event => pickers.forEach(picker => { if (!picker.contains(event.target)) picker.open = false; }));
    document.addEventListener('keydown', event => {
        if (event.key !== 'Escape') return;
        const picker = pickers.find(item => item.open && item.contains(document.activeElement));
        if (!picker) return;
        event.preventDefault();
        event.stopPropagation();
        picker.open = false;
        picker.querySelector('summary').focus();
    }, true);

    const dialog = form.closest('dialog');
    if (dialog?.id === 'labor-edit-dialog') {
        form.querySelector('[data-plan-edit-back]')?.setAttribute('hidden', '');
        const cancel = form.querySelector('[data-plan-edit-cancel]');
        cancel?.removeAttribute('hidden');
        cancel?.addEventListener('click', () => dialog.close());
        loadPlanContext();
    } else if (dialog) {
        const trigger = document.querySelector('[data-plan-open]');
        function openDialog() {
            dialog.showModal();
            loadPlanContext();
            loadScheduledShifts();
            (dialog.querySelector('[data-plan-error]') ?? date).focus();
        }
        trigger.addEventListener('click', openDialog);
        dialog.querySelectorAll('[data-plan-close]').forEach(button =>
            button.addEventListener('click', () => dialog.close()));
        dialog.addEventListener('close', () => trigger.focus({ preventScroll: true }));
        if (dialog.dataset.openOnLoad === 'true') openDialog();
    } else {
        form.querySelector('[data-plan-edit-cancel]')?.setAttribute('hidden', '');
        loadPlanContext();
    }
    }

    initializePlanForm(document.querySelector('.labor-form'));

    const editDialog = document.getElementById('labor-edit-dialog');
    if (!editDialog) return;
    const editContent = editDialog.querySelector('[data-edit-dialog-content]');
    let editTrigger = null;
    editDialog.querySelector('[data-edit-dialog-close]').addEventListener('click', () => editDialog.close());
    editDialog.addEventListener('close', () => editTrigger?.focus({ preventScroll: true }));

    function showEditMessage(message) {
        const paragraph = document.createElement('p');
        paragraph.className = 'labor-message labor-message-error';
        paragraph.setAttribute('role', 'alert');
        paragraph.textContent = message;
        editContent.replaceChildren(paragraph);
    }

    function setupEditForm(html) {
        editContent.innerHTML = html;
        const form = editContent.querySelector('.labor-form');
        if (!form) { showEditMessage('Không tải được phiếu chỉnh sửa. Vui lòng thử lại.'); return; }
        window.BattSelect?.init(editContent);
        initializePlanForm(form);
        form.addEventListener('submit', async event => {
            event.preventDefault();
            const submit = form.querySelector('button[type="submit"]');
            submit.disabled = true;
            try {
                const response = await fetch(form.action, { method: 'POST', body: new FormData(form),
                    headers: { 'X-Requested-With': 'XMLHttpRequest' } });
                if (!response.ok || response.redirected) throw new Error();
                if ((response.headers.get('content-type') || '').includes('application/json')) {
                    const result = await response.json();
                    if (!result.success) throw new Error();
                    window.location.reload();
                } else {
                    setupEditForm(await response.text());
                    editContent.querySelector('[data-plan-error]')?.focus();
                }
            } catch {
                submit.disabled = false;
                let message = form.querySelector('[data-plan-edit-request-error]');
                if (!message) {
                    message = document.createElement('p');
                    message.className = 'labor-message labor-message-error';
                    message.setAttribute('role', 'alert');
                    message.dataset.planEditRequestError = '';
                    form.querySelector('.labor-form-body').prepend(message);
                }
                message.textContent = 'Không thể lưu phân công. Vui lòng kiểm tra lại và thử lại.';
                message.scrollIntoView({ block: 'nearest' });
            }
        });
    }

    document.addEventListener('click', async event => {
        const link = event.target.closest('a[data-open-plan-edit], a[data-plan-edit]');
        if (!link || event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
        event.preventDefault();
        editTrigger = link;
        const createDialog = document.getElementById('labor-create-dialog');
        if (createDialog?.open) createDialog.close();
        const loading = document.createElement('p');
        loading.className = 'labor-message';
        loading.setAttribute('role', 'status');
        loading.textContent = 'Đang tải phiếu chỉnh sửa...';
        editContent.replaceChildren(loading);
        editDialog.showModal();
        try {
            const url = new URL(link.href, location.href);
            url.searchParams.set('handler', 'EditForm');
            const response = await fetch(url, { cache: 'no-store' });
            if (!response.ok || response.redirected) throw new Error();
            setupEditForm(await response.text());
            editContent.querySelector('[data-plan-date]')?.focus();
        } catch {
            showEditMessage('Không tải được phiếu chỉnh sửa. Ca có thể không còn được phép chỉnh sửa.');
        }
    });
})();
