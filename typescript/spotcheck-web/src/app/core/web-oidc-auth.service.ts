import { Injectable, WritableSignal, inject, signal } from '@angular/core';
import { User, UserManager, WebStorageStateStore } from 'oidc-client-ts';
import { LocalAuthTokenService } from './auth-token.service';
import { NativeBridgeService } from './native-bridge.service';

interface LocalOidcConfig {
  authority: string;
  issuer?: string;
  clientId: string;
  scope: string;
  redirectUri: string;
  authorizationEndpoint?: string;
  tokenEndpoint?: string;
}

interface BrainAuthConfig {
  providers?: { authority: string; displayName?: string }[];
}

const PROMPT_LOGIN_KEY = 'spotcheck_web_prompt_login';

/**
 * Browser OIDC Authorization Code + PKCE service backed by `oidc-client-ts`.
 * Loads optional gitignored `/auth.local.json` so production/local tenant settings
 * stay cleanly decoupled from the committed codebase.
 */
@Injectable({ providedIn: 'root' })
export class WebOidcAuthService {
  private readonly tokenService = inject(LocalAuthTokenService);
  private readonly bridge = inject(NativeBridgeService, { optional: true });

  private userManager: UserManager | null = null;
  private initPromise: Promise<void> | null = null;

  readonly isEmbeddedInNative: boolean = this.bridge !== null;
  readonly isOidcConfigured: WritableSignal<boolean> = signal<boolean>(false);
  /** What the Brain calls the sign-in provider, for example "Google". */
  readonly providerName: WritableSignal<string | null> = signal<string | null>(null);
  readonly isSignedIn: WritableSignal<boolean> = signal<boolean>(false);
  readonly oidcIdentity: WritableSignal<string | null> = signal<string | null>(null);
  readonly oidcDisplayName: WritableSignal<string | null> = signal<string | null>(null);
  readonly oidcPictureUrl: WritableSignal<string | null> = signal<string | null>(null);
  readonly nativeColorScheme: WritableSignal<'system' | 'light' | 'dark' | null> = signal<
    'system' | 'light' | 'dark' | null
  >(null);
  readonly authError: WritableSignal<string | null> = signal<string | null>(null);

  init(): Promise<void> {
    if (!this.initPromise) {
      this.initPromise = this.loadConfigAndRestore();
    }
    return this.initPromise;
  }

  async signIn(): Promise<void> {
    await this.init();
    if (!this.userManager) {
      this.authError.set('OIDC is not configured (missing public/auth.local.json).');
      return;
    }
    this.authError.set(null);
    const shouldPromptLogin = this.consumePromptLoginFlag();
    await this.userManager.signinRedirect(shouldPromptLogin ? { prompt: 'login' } : undefined);
  }

  async completeSignInCallback(): Promise<boolean> {
    await this.init();
    if (!this.userManager) {
      this.authError.set('OIDC is not configured.');
      return false;
    }

    try {
      const user = await this.userManager.signinRedirectCallback();
      this.applyUser(user);
      this.authError.set(null);
      return true;
    } catch (err) {
      const message = err instanceof Error ? err.message : 'OIDC sign-in callback failed.';
      this.authError.set(message);
      return false;
    }
  }

  async signOut(): Promise<void> {
    await this.init();
    if (this.userManager) {
      await this.userManager.removeUser();
    }
    this.setPromptLoginFlag(true);
    this.isSignedIn.set(false);
    this.oidcIdentity.set(null);
    this.oidcDisplayName.set(null);
    this.oidcPictureUrl.set(null);
    this.tokenService.setBearerToken(null);
  }

  private async loadProviderName(authority: string): Promise<void> {
    const plain = (url: string): string => url.replace(/\/+$/, '');
    try {
      const resp = await fetch('/api/auth/config', { cache: 'no-store' });
      const cfg = (await resp.json()) as BrainAuthConfig;
      const provider = cfg.providers?.find((p) => plain(p.authority) === plain(authority));
      this.providerName.set(provider?.displayName ?? null);
    } catch {
      // The pages say "Sign in" without a name.
    }
  }

  private async loadConfigAndRestore(): Promise<void> {
    if (typeof window === 'undefined') return;

    // Embedded inside Android SpotCheck WebView: acquire fresh OIDC token from native host.
    if (this.bridge) {
      try {
        const payload = await this.bridge.requestToken();
        this.isOidcConfigured.set(true);
        this.isSignedIn.set(true);
        this.oidcIdentity.set(payload.oidcIdentity);
        this.oidcDisplayName.set(payload.oidcIdentity);
        if (payload.colorScheme) {
          this.nativeColorScheme.set(payload.colorScheme);
        }
        this.tokenService.setBearerToken(payload.accessToken);
        return;
      } catch (err) {
        this.authError.set(err instanceof Error ? err.message : 'Native token bridge failed.');
        return;
      }
    }

    try {
      const resp = await fetch('/auth.local.json', { cache: 'no-store' });
      if (!resp.ok) {
        this.isOidcConfigured.set(false);
        return;
      }

      const cfg = (await resp.json()) as LocalOidcConfig;
      if (!cfg.authority || !cfg.clientId || !cfg.redirectUri) {
        this.isOidcConfigured.set(false);
        return;
      }

      void this.loadProviderName(cfg.authority);

      const resolveUrl = (u: string): string =>
        u.startsWith('http://') || u.startsWith('https://')
          ? u
          : new URL(u, window.location.origin).toString();

      this.userManager = new UserManager({
        authority: cfg.authority,
        client_id: cfg.clientId,
        redirect_uri: cfg.redirectUri,
        response_type: 'code',
        scope: cfg.scope,
        userStore: new WebStorageStateStore({ store: window.sessionStorage }),
        automaticSilentRenew: false,
        metadata:
          cfg.authorizationEndpoint && cfg.tokenEndpoint
            ? {
                issuer: cfg.issuer ?? cfg.authority,
                authorization_endpoint: resolveUrl(cfg.authorizationEndpoint),
                token_endpoint: resolveUrl(cfg.tokenEndpoint),
              }
            : undefined,
      });

      this.isOidcConfigured.set(true);

      const existing = await this.userManager.getUser();
      if (existing && !existing.expired) {
        this.applyUser(existing);
      }
    } catch {
      this.isOidcConfigured.set(false);
    }
  }

  private applyUser(user: User): void {
    this.isSignedIn.set(true);
    const p = user.profile;
    const identity =
      (typeof p.email === 'string' && p.email) ||
      (typeof p.preferred_username === 'string' && p.preferred_username) ||
      (typeof p.name === 'string' && p.name) ||
      p.sub;
    this.oidcIdentity.set(identity);
    this.oidcDisplayName.set(typeof p.name === 'string' && p.name ? p.name : identity);
    this.oidcPictureUrl.set(typeof p.picture === 'string' && p.picture ? p.picture : null);
    if (user.access_token) {
      this.tokenService.setBearerToken(user.access_token);
    }
  }

  private setPromptLoginFlag(value: boolean): void {
    try {
      if (value) {
        window.sessionStorage.setItem(PROMPT_LOGIN_KEY, '1');
      } else {
        window.sessionStorage.removeItem(PROMPT_LOGIN_KEY);
      }
    } catch {
      // Ignore storage restrictions
    }
  }

  private consumePromptLoginFlag(): boolean {
    try {
      const flag = window.sessionStorage.getItem(PROMPT_LOGIN_KEY) === '1';
      window.sessionStorage.removeItem(PROMPT_LOGIN_KEY);
      return flag;
    } catch {
      return false;
    }
  }
}
