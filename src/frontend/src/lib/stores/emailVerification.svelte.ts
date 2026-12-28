export interface VerificationDelivery {
  verificationEmailSent: boolean;
  verificationEmailStatus: 'sent' | 'unavailable' | 'cooldown' | 'not-required';
  retryAfterSeconds?: number;
}

export const emailVerificationNotice = $state<{ email: string; delivery: VerificationDelivery | null }>({
  email: '',
  delivery: null
});

export function recordVerificationDelivery(email: string, delivery: VerificationDelivery) {
  emailVerificationNotice.email = email.trim().toLowerCase();
  emailVerificationNotice.delivery = delivery;
}
