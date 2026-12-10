/**
 * entityLabel.ts — human-readable names for Dataverse entity logical names, shared by the Add Files step
 * ("Related to: X (Matter)"), the Send Email step's default text and the upload preflight's refusal message (#3355).
 */

/**
 * Convert a Dataverse entity logical name to a human-readable label.
 * Example: "sprk_document" -> "Document", "sprk_matter" -> "Matter", "account" -> "Account".
 *
 * @param emptyLabel what an empty logical name reads as (default "Record"; the email text, which sits mid-sentence, passes "record")
 */
export function formatEntityTypeLabel(entityType: string, emptyLabel = "Record"): string {
    if (!entityType) return emptyLabel;
    // Strip the publisher prefix (sprk_, new_, msdyn_, ...) and capitalize
    const stripped = entityType.replace(/^[a-z]+_/, "");
    return stripped.charAt(0).toUpperCase() + stripped.slice(1);
}

/** The label in running text with its indefinite article: "a contact", "an account", "an event". */
export function labelWithArticle(entityType: string): string {
    const label = formatEntityTypeLabel(entityType).toLowerCase();
    return `${/^[aeiou]/.test(label) ? "an" : "a"} ${label}`;
}
