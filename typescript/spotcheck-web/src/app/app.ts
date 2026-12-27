import { Component, OnInit, signal } from '@angular/core';
import { MatButtonModule } from '@angular/material/button';
import { MatIconModule } from '@angular/material/icon';
import { MatMenuModule } from '@angular/material/menu';
import { MatToolbarModule } from '@angular/material/toolbar';
import { MatTooltipModule } from '@angular/material/tooltip';
import { RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';

type ColorSchemePref = 'system' | 'light' | 'dark';

@Component({
  selector: 'app-root',
  imports: [
    MatButtonModule,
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
  readonly colorScheme = signal<ColorSchemePref>('system');

  ngOnInit(): void {
    this.restoreColorScheme();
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
