.pragma library

function formatSize(bytes) {
    const size = Math.max(0, Number(bytes) || 0)
    if (size >= 1024 ** 3) return (size / 1024 ** 3).toFixed(2) + " GB"
    if (size >= 1024 ** 2) return (size / 1024 ** 2).toFixed(1) + " MB"
    if (size >= 1024) return (size / 1024).toFixed(1) + " KB"
    return size + " B"
}
