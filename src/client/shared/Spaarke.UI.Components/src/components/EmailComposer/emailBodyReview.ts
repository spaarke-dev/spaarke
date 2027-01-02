/**
 * emailBodyReview.ts - what the person checks when the server did not send an email because of its body.
 *
 * A drafted email's formatting is limited to text. `spaarke_send_email` applies that at Send (SendEmailTool.cs `TryLimitBody`) and
 * sends nothing when it left something out, when a link's words are not its address and the person has not been shown that address, or when
 * the body is too long or cannot be read. Only the MCP host path produces these codes.
 *
 * Every sentence the person reads about it is in {@link EMAIL_BODY_TEXT}, so the wording is changed in one place.
 */
import { SendCommunicationError } from '../../services/communicationApi';

/** Reason codes of `spaarke_send_email` about the body (SendEmailTool.cs). Nothing was sent and nothing is kept under the key. */
export const MCP_SEND_BODY_REDUCED_CODE = 'mcp.email_body_reduced';
export const MCP_SEND_LINKS_NOT_ACKNOWLEDGED_CODE = 'mcp.email_links_not_acknowledged';
export const MCP_SEND_BODY_TOO_LARGE_CODE = 'mcp.email_body_too_large';
export const MCP_SEND_BODY_UNREADABLE_CODE = 'mcp.email_body_unreadable';
export const MCP_SEND_BODY_TOO_LONG_CODE = 'mcp.email_body_too_long';

/** Every sentence the person reads about an email body that was not sent. */
export const EMAIL_BODY_TEXT = {
  reducedTitle: 'Check your email, then send it',
  reduced: 'Some formatting was removed from this email, so check it and then press Send again.',
  linksTitle: 'Check the links, then send',
  links: 'The words of these links do not show where they go. Check each address, then press Send again.',
  /** Instead of `links` when it follows `reduced`. */
  linksToo: 'The words of these links do not show where they go, so check each address too.',
  linkWithoutWords: '(a link with no words)',
  notSentTitle: 'Email not sent',
  /** Instead of `reduced` when the person changed the email while it was being sent, so the editor keeps their version. */
  ownVersionKept:
    'You changed this email while it was being sent, so Spaarke kept your version. Check it, then press Send again.',
  tooLarge: 'This email is too long or its formatting is too complex. Shorten or simplify it, then press Send again.',
  unreadable: "Spaarke could not read this email's formatting. Switch it to plain text, then press Send again.",
  tooLong: 'This email is too long. Shorten it to 100,000 characters or fewer, then press Send again.',
  draftKept: 'Your draft is still here.',
} as const;

/** A link whose words are not its address. */
export interface IEmailReviewLink {
  /** The words, on one line; empty when the link shows none. */
  text: string;
  /** The web address, or the email address of a mail link. */
  target: string;
}

/** A send the server refused until the person has looked at the body: what to put in the editor, and the links to show. */
export class EmailBodyReviewError extends SendCommunicationError {
  /** The body as it can be sent. Absent when nothing was left out of it. */
  readonly reducedBody?: string;
  readonly links: readonly IEmailReviewLink[];

  constructor(refusal: SendCommunicationError, review: { reducedBody?: string; links: readonly IEmailReviewLink[] }) {
    super(refusal.status, refusal.code, refusal.detail, refusal.correlationId);
    this.name = 'EmailBodyReviewError';
    this.reducedBody = review.reducedBody;
    this.links = review.links;
    // The base class sets its own prototype (see there).
    Object.setPrototypeOf(this, EmailBodyReviewError.prototype);
  }
}

/**
 * The words for a refusal whose reduced body did not go into the editor, because the person had changed the email by then. Its links are
 * still listed: the next Send says they were shown.
 */
export function describeOwnVersionKept(links: readonly IEmailReviewLink[]): { title: string; message: string } {
  const text = EMAIL_BODY_TEXT;
  return {
    title: text.notSentTitle,
    message: links.length > 0 ? `${text.ownVersionKept} ${text.linksToo}` : text.ownVersionKept,
  };
}

/** The words for a send refused because of its body, or `undefined` for any other failure. */
export function describeBodyRefusal(
  err: SendCommunicationError
): { title: string; message: string; links?: readonly IEmailReviewLink[] } | undefined {
  const text = EMAIL_BODY_TEXT;
  const links = err instanceof EmailBodyReviewError && err.links.length > 0 ? err.links : undefined;
  switch (err.code) {
    case MCP_SEND_BODY_REDUCED_CODE:
      return {
        title: text.reducedTitle,
        message: links ? `${text.reduced} ${text.linksToo}` : text.reduced,
        ...(links ? { links } : {}),
      };
    case MCP_SEND_LINKS_NOT_ACKNOWLEDGED_CODE:
      return { title: text.linksTitle, message: text.links, ...(links ? { links } : {}) };
    case MCP_SEND_BODY_TOO_LARGE_CODE:
      return { title: text.notSentTitle, message: `${text.tooLarge} ${text.draftKept}` };
    case MCP_SEND_BODY_UNREADABLE_CODE:
      return { title: text.notSentTitle, message: `${text.unreadable} ${text.draftKept}` };
    case MCP_SEND_BODY_TOO_LONG_CODE:
      return { title: text.notSentTitle, message: `${text.tooLong} ${text.draftKept}` };
    default:
      return undefined;
  }
}
