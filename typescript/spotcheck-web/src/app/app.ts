import { Component, OnInit, computed, inject, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatDividerModule } from '@angular/material/divider';
import { MatIconModule } from '@angular/material/icon';
import { MatMenuModule } from '@angular/material/menu';
import { MatToolbarModule } from '@angular/material/toolbar';
import { MatTooltipModule } from '@angular/material/tooltip';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { AccountApiService } from './core/account-api.service';

type ColorSchemePref = 'system' | 'light' | 'dark';

@Component({
  selector: 'app-root',
  imports: [
    MatButtonModule,
    MatDividerModule,
    MatIconModule,
    MatMenuModule,
    MatToolbarModule,
    MatTooltipModule,
    RouterLink,
    RouterLinkActive,
    RouterOutlet,
  ],
  templateUrl: './app.html',
  styleUrl: './app.css',
})
export class App implements OnInit {
  private readonly accountApi = inject(AccountApiService);

  readonly colorScheme = signal<ColorSchemePref>('system');
  readonly profile = this.accountApi.currentProfile;

  readonly displayName = computed(() => {
    const p = this.profile();
    return p?.preferredName?.trim() || p?.oidcIdentity || 'Athlete';
  });

  readonly oidcIdentity = computed(() => this.profile()?.oidcIdentity ?? '');

  readonly avatarUrl = computed(() => this.profile()?.avatarUrl || null);

  readonly avatarInitial = computed(() => {
    const label = this.displayName().trim();
    return label.length > 0 ? label[0].toUpperCase() : 'A';
  });

  ngOnInit(): void {
    this.restoreColorScheme();
    void this.accountApi.getProfile();
  }

  setColorScheme(pref: ColorSchemePref): void {
    this.colorScheme.set(pref);
    document.documentElement.style.colorScheme = pref === 'system' ? 'light dark' : pref;
    try {
      globalThis.localStorage?.setItem('spotcheck_color_scheme', pref);
    } catch {
      // Ignore storage restrictions
    }
  }

  colorSchemeIcon(): string {
    switch (this.colorScheme()) {
      case 'light':
        return 'light_mode';
      case 'dark':
        return 'dark_mode';
      default:
        return 'contrast';
    }
  }

  colorSchemeLabel(): string {
    switch (this.colorScheme()) {
      case 'light':
        return 'Light';
      case 'dark':
        return 'Dark';
      default:
        return 'System';
    }
  }

  private restoreColorScheme(): void {
    try {
      const saved = globalThis.localStorage?.getItem('spotcheck_color_scheme');
      if (saved === 'light' || saved === 'dark' || saved === 'system') {
        this.setColorScheme(saved);
        return;
      }
    } catch {
      // Ignore storage restrictions
    }
    this.setColorScheme('system');
  }
}
