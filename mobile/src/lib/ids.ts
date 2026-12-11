import { randomUUID } from 'expo-crypto';

/** A new Idempotency-Key. Create it when the user starts an action, reuse it on retry. */
export function newIdempotencyKey(): string {
  return randomUUID();
}
