window.mosnadImages = window.mosnadImages || {
    measureDataUrl: (dataUrl) => new Promise((resolve) => {
        const img = new Image();
        img.onload = () => resolve({ width: img.naturalWidth || 900, height: img.naturalHeight || 600 });
        img.onerror = () => resolve({ width: 900, height: 600 });
        img.src = dataUrl;
    })
};
