import { Component, OnInit, inject, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatCardModule } from '@angular/material/card';
import { Router, RouterLink } from '@angular/router';
import { AccountApiService } from '../../core/account-api.service';
import { RETURN_URL_KEY } from '../../core/auth.guard';
import { WebOidcAuthService } from '../../core/web-oidc-auth.service';

@Component({
  selector: 'app-auth-callback',
  standalone: true,
  imports: [MatButtonModule, MatCardModule, RouterLink],
  template: `
    <div class="callback-shell">
      <mat-card appearance="outlined" class="callback-card">
        <h1>{{ error() ? 'Sign-in failed' : 'Completing sign-in…' }}</h1>
        @if (error(); as err) {
          <p class="error-text">{{ err }}</p>
          <a mat-flat-button routerLink="/gyms">Back to SpotCheck</a>
        } @else {
          <p class="status-text">Exchanging authorization code with {{ providerName() ?? 'the sign-in provider' }}…</p>
        }
      </mat-card>
    </div>
  `,
  styles: `
    .callback-shell {
      display: flex;
      justify-content: center;
      padding: 64px 16px;
    }
    .callback-card {
      width: min(420px, 100%);
      padding: 20px 24px;
      background: var(--surface);
      border-color: var(--border);
      display: flex;
      flex-direction: column;
      gap: 12px;
    }
    h1 {
      font-size: 1.2rem;
    }
    .status-text {
      margin: 0;
      color: var(--muted);
      font-size: 0.9rem;
    }
    .error-text {
      margin: 0;
      color: var(--danger);
      font-size: 0.875rem;
    }
  `,
})
export class AuthCallbackComponent implements OnInit {
  private readonly oidc = inject(WebOidcAuthService);
  private readonly accountApi = inject(AccountApiService);
  private readonly router = inject(Router);

  private readonly providerName = this.oidc.providerName;
  private readonly error = signal<string | null>(null);

  async ngOnInit(): Promise<void> {
    const ok = await this.oidc.completeSignInCallback();
    if (ok) {
      try {
        await this.accountApi.getProfile();
      } catch {
        if (this.accountApi.accessDenied()) {
          await this.router.navigateByUrl('/enroll', { replaceUrl: true });
          return;
        }
      }
      let target = '/gyms';
      try {
        const saved = window.sessionStorage.getItem(RETURN_URL_KEY);
        window.sessionStorage.removeItem(RETURN_URL_KEY);
        if (saved && saved.startsWith('/')) {
          target = saved;
        }
      } catch {
        // Ignore storage restrictions
      }
      await this.router.navigateByUrl(target, { replaceUrl: true });
    } else {
      this.error.set(this.oidc.authError() ?? 'Unable to complete sign-in.');
    }
  }
}
