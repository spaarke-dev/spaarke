/**
 * entityLabel.ts — human-readable names for Dataverse entity logical names, shared by the Add Files step
 * ("Related to: X (Matter)") and the upload preflight's refusal message (#3355).
 */

/**
 * Convert a Dataverse entity logical name to a human-readable label.
 * Example: "sprk_document" -> "Document", "sprk_matter" -> "Matter"
 */
export function formatEntityTypeLabel(entityType: string): string {
    if (!entityType) return "Record";
    // Strip common prefixes and capitalize
    const stripped = entityType.replace(/^sprk_/, "").replace(/^new_/, "");
    return stripped.charAt(0).toUpperCase() + stripped.slice(1);
}

/** The label in running text with its indefinite article: "a contact", "an account", "an event". */
export function labelWithArticle(entityType: string): string {
    const label = formatEntityTypeLabel(entityType).toLowerCase();
    return `${/^[aeiou]/.test(label) ? "an" : "a"} ${label}`;
}
