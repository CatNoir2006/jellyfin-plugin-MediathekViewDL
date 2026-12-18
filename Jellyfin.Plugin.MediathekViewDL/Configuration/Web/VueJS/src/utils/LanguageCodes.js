/**
 * Splits the language input of a subscription ("deu, eng") into the list of codes
 * the server expects. Commas, semicolons and whitespace separate codes; empty entries
 * and duplicates are dropped.
 * @param {string|null|undefined} text The input.
 * @returns {string[]} The codes, lowercased.
 */
export function splitLanguageCodes(text) {
    if (!text) {
        return []
    }

    const codes = String(text)
        .split(/[\s,;]+/)
        .map(code => code.trim().toLowerCase())
        .filter(code => code.length > 0)
    return [...new Set(codes)]
}

/**
 * Shows a stored list of language codes in the input field.
 * @param {string[]|string|null|undefined} codes The stored codes.
 * @returns {string} The codes joined with ", ".
 */
export function joinLanguageCodes(codes) {
    if (!codes) {
        return ''
    }

    return (Array.isArray(codes) ? codes : splitLanguageCodes(codes)).join(', ')
}
