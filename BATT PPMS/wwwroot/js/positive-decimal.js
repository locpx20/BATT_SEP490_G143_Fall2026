(() => {
    const isQuantity = target => target instanceof HTMLInputElement && target.matches('[data-positive-decimal]');

    document.addEventListener('keydown', event => {
        if (isQuantity(event.target) && !event.ctrlKey && !event.metaKey && !event.altKey && /^[eE+\-]$/.test(event.key)) {
            event.preventDefault();
        }
    });

    document.addEventListener('beforeinput', event => {
        if (isQuantity(event.target) && event.inputType === 'insertText' && event.data && /[^0-9.,]/.test(event.data)) {
            event.preventDefault();
        }
    });

    document.addEventListener('paste', event => {
        if (isQuantity(event.target) && !/^\d+(?:[.,]\d+)?$/.test(event.clipboardData.getData('text').trim())) {
            event.preventDefault();
        }
    });
})();
