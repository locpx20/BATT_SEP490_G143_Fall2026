(() => {
    const bags = document.getElementById('qc-bag-count');
    if (!bags) return;

    const form = bags.form;
    const shift = form.elements.assignmentId;
    const weight = form.querySelector('[data-qc-bag-weight]');
    const consumedMaterial = form.querySelector('[data-qc-consumed-material]');
    const bagLimit = form.querySelector('[data-qc-bag-limit]');
    const incident = form.elements.hasShiftIncident;
    const exceptionField = form.querySelector('[data-qc-exception]');
    const reason = form.elements.exceptionReason;
    const lot = form.querySelector('#qc-lot-preview');
    const format = new Intl.NumberFormat('vi-VN');
    let isRecheck = false;

    function updatePreview() {
        const count = bags.valueAsNumber;
        const selected = shift.selectedOptions[0];
        const hasShift = Boolean(selected?.value);
        const consumedKg = Number(selected?.dataset.consumedMaterialKg || 0);
        const producedKg = Number(selected?.dataset.producedFinishedKg || 0);
        const kgPerBag = Number(bags.dataset.kgPerBag);
        const remainingKg = Math.max(0, consumedKg - producedKg);
        const maxBags = Math.floor(remainingKg / kgPerBag);
        if (hasShift) bags.max = String(maxBags);
        if (consumedMaterial) consumedMaterial.value = format.format(consumedKg) + ' kg';
        if (bagLimit) bagLimit.value = hasShift
            ? `Số bao tối đa có thể gửi thêm: ${format.format(maxBags)} bao`
            : '';
        const validBags = Number.isInteger(count) && count >= 1 && count <= maxBags;
        bags.setCustomValidity(!hasShift || !bags.value || validBags ? ''
            : maxBags < 1
                ? 'Ca này chưa có nguyên liệu tiêu thụ được ghi nhận từ Máy băm.'
                : `Số bao tối đa của ca này là ${maxBags} bao theo lượng nguyên liệu đã tiêu thụ.`);
        weight.value = validBags
            ? ' · Tổng ' + format.format(count * kgPerBag) + ' kg'
            : '';
        const prefix = selected?.dataset.lotPrefix;
        const sequence = selected?.dataset.nextSequence || 1;
        lot.value = selected?.dataset.recheckLot || (prefix && validBags ? `${prefix}${sequence}-${count}` : '');
        lot.parentElement.hidden = !lot.value;
    }

    function updateException() {
        const required = !isRecheck && incident.value === 'true';
        exceptionField.hidden = !required;
        reason.disabled = !required;
        reason.required = required;
        updatePreview();
    }

    function selectShift() {
        const selected = shift.selectedOptions[0];
        const recheck = Boolean(selected?.dataset.recheckLot);
        if (recheck || isRecheck) {
            bags.value = selected?.dataset.recheckBags || '';
            incident.value = 'false';
        }
        isRecheck = recheck;
        bags.disabled = recheck;
        incident.disabled = recheck;
        bags.closest('.closeout-field').hidden = recheck && !selected.dataset.recheckBags;
        incident.closest('.closeout-field').hidden = recheck;
        incident.dispatchEvent(new Event('change', { bubbles: true }));
    }

    bags.addEventListener('input', updatePreview);
    shift.addEventListener('change', selectShift);
    incident.addEventListener('change', updateException);
    selectShift();
})();
