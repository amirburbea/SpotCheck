import { Injectable, InjectionToken, Signal, signal } from '@angular/core';

export interface AuthTokenProvider {
  getBearerToken(): string | null;
  setBearerToken(token: string | null): void;
}

export const AUTH_TOKEN_PROVIDER: InjectionToken<AuthTokenProvider> =
  new InjectionToken<AuthTokenProvider>('AUTH_TOKEN_PROVIDER');

/**
 * In-memory bearer token holder populated by WebOidcAuthService after OIDC PKCE sign-in.
 */
@Injectable({ providedIn: 'root' })
export class LocalAuthTokenService implements AuthTokenProvider {
  private readonly token = signal<string | null>(null);

  readonly bearerToken: Signal<string | null> = this.token.asReadonly();

  getBearerToken(): string | null {
    return this.token();
  }

  setBearerToken(next: string | null): void {
    const trimmed = next?.trim() || null;
    this.token.set(trimmed);
  }
}
