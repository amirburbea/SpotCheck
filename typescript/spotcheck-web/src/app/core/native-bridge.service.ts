import { Injectable, WritableSignal, signal } from '@angular/core';

export type NativeColorScheme = 'system' | 'light' | 'dark';

export interface NativeHostTokenPayload {
  accessToken: string;
  oidcIdentity: string;
}

interface SpotCheckWebMessagePort {
  postMessage(message: string): void;
  onmessage: ((event: MessageEvent<string>) => void) | null;
}

declare global {
  interface Window {
    spotcheckHost?: SpotCheckWebMessagePort;
  }
}

/**
 * Only registered in main.ts when running inside the Android SpotCheck WebView
 * (where `WebViewCompat.addWebMessageListener` injects `window.spotcheckHost`
 * strictly for the trusted origin).
 *
 * Consumers inject this via `inject(NativeBridgeService, { optional: true })`.
 */
@Injectable()
export class NativeBridgeService {
  /** The theme chosen in the app. It comes with the token, and again whenever it changes. */
  readonly colorScheme: WritableSignal<NativeColorScheme | null> = signal<NativeColorScheme | null>(null);

  private pendingResolve: ((payload: NativeHostTokenPayload) => void) | null = null;
  private pendingReject: ((err: Error) => void) | null = null;

  constructor() {
    const host = window.spotcheckHost;
    if (host) {
      host.onmessage = (event: MessageEvent<string>) => {
        try {
          const data = JSON.parse(event.data) as {
            type?: string;
            accessToken?: string;
            oidcIdentity?: string;
            colorScheme?: NativeColorScheme;
            error?: string;
          };
          if (data.colorScheme) {
            this.colorScheme.set(data.colorScheme);
          }
          if (data.type === 'token') {
            if (data.error) {
              this.pendingReject?.(new Error(data.error));
            } else if (data.accessToken) {
              this.pendingResolve?.({
                accessToken: data.accessToken,
                oidcIdentity: data.oidcIdentity ?? 'athlete',
              });
            }
            this.pendingResolve = null;
            this.pendingReject = null;
          }
        } catch {
          // Ignore malformed host messages
        }
      };
    }
  }

  requestToken(): Promise<NativeHostTokenPayload> {
    const host = window.spotcheckHost;
    if (!host) {
      return Promise.reject(new Error('Native host bridge unavailable.'));
    }

    return new Promise<NativeHostTokenPayload>((resolve, reject) => {
      const timer = window.setTimeout(() => {
        this.pendingResolve = null;
        this.pendingReject = null;
        reject(new Error('Timed out waiting for native auth token.'));
      }, 8000);

      this.pendingResolve = (payload) => {
        window.clearTimeout(timer);
        resolve(payload);
      };
      this.pendingReject = (err) => {
        window.clearTimeout(timer);
        reject(err);
      };

      host.postMessage(JSON.stringify({ type: 'getToken' }));
    });
  }
}
