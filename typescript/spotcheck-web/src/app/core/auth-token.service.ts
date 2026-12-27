import { Injectable, InjectionToken, signal } from '@angular/core';

export interface AuthTokenProvider {
  getBearerToken(): string;
  setBearerToken(token: string): void;
}

export const AUTH_TOKEN_PROVIDER = new InjectionToken<AuthTokenProvider>('AUTH_TOKEN_PROVIDER');

const STORAGE_KEY = 'spotcheck_web_bearer_token';
const DEFAULT_DEV_TOKEN = 'spotcheck-dev-token';

/**
 * Decoupled bearer token source for the WebUI.
 * Uses the Brain's dev bearer token by default in local development; swap to OIDC PKCE
 * via DI without changing any API client or feature component.
 */
@Injectable({ providedIn: 'root' })
export class LocalAuthTokenService implements AuthTokenProvider {
  private readonly token = signal<string>(this.loadInitialToken());

  readonly bearerToken = this.token.asReadonly();

  getBearerToken(): string {
    return this.token();
  }

  setBearerToken(next: string): void {
    const trimmed = next.trim() || DEFAULT_DEV_TOKEN;
    this.token.set(trimmed);
    try {
      globalThis.localStorage?.setItem(STORAGE_KEY, trimmed);
    } catch {
      // Ignore storage restrictions
    }
  }

  private loadInitialToken(): string {
    try {
      return globalThis.localStorage?.getItem(STORAGE_KEY) || DEFAULT_DEV_TOKEN;
    } catch {
      return DEFAULT_DEV_TOKEN;
    }
  }
}
