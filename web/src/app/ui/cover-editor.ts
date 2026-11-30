import { Component, effect, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { AuthService } from '../core/auth';
import { SubsonicApi } from '../core/subsonic';

@Component({
  selector: 'app-cover-editor',
  imports: [FormsModule],
  template: `
    @if (auth.session()?.isAdmin) {
      <button type="button" (click)="toggle()" [disabled]="busy()" [attr.aria-expanded]="open()">Change cover</button>
      @if (open()) {
        <form class="editor" (ngSubmit)="save()" aria-label="Change cover art" [attr.aria-busy]="busy()">
          <p class="muted small">Choose a PNG or JPEG, up to 10 MB and 4096 × 4096 pixels.</p>
          <label>Image file<input type="file" accept="image/png,image/jpeg" [disabled]="busy()" (change)="choose($event)" /></label>
          <label>Or image URL<input type="url" name="imageUrl" [(ngModel)]="url" [disabled]="busy()" placeholder="https://example.com/cover.jpg" /></label>
          @if (file()) { <p class="small">Selected: {{ file()!.name }}</p> }
          <div class="actions"><button type="submit" [disabled]="busy() || !canSave()">{{ busy() ? 'Saving…' : 'Save cover' }}</button><button type="button" (click)="toggle()" [disabled]="busy()">Cancel</button></div>
          @if (error()) { <p class="error" role="alert">{{ error() }}</p> }
        </form>
      }
      @if (saved()) { <p role="status">Cover updated.</p> }
    }
  `,
  styles: `
    :host { display:block;margin-top:.65rem;min-width:0; }
    .editor { display:grid;gap:.65rem;max-width:30rem;padding:1rem;margin-top:.5rem;border:1px solid var(--border);border-radius:.5rem; }
    label { display:grid;gap:.35rem;min-width:0; } input { width:100%;min-width:0;box-sizing:border-box; }
    .actions { display:flex;flex-wrap:wrap;gap:.5rem; } p { margin:0;overflow-wrap:anywhere; }
  `,
})
export class CoverEditor {
  protected readonly auth = inject(AuthService);
  private readonly api = inject(SubsonicApi);
  readonly id = input.required<string>();
  protected readonly open = signal(false);
  protected readonly busy = signal(false);
  protected readonly error = signal('');
  protected readonly saved = signal(false);
  protected readonly file = signal<File | null>(null);
  protected url = '';
  constructor() {
    effect(() => { this.id();this.open.set(false);this.saved.set(false);this.error.set('');this.file.set(null);this.url=''; });
  }
  protected canSave(): boolean { return !!this.file() !== !!this.url.trim(); }
  protected toggle(): void { this.open.update(v=>!v);this.error.set('');this.saved.set(false);this.file.set(null);this.url=''; }
  protected choose(event: Event): void { this.file.set((event.target as HTMLInputElement).files?.[0] ?? null);this.error.set(''); }
  protected async save(): Promise<void> {
    if (this.busy() || !this.canSave()) return;
    const file=this.file();
    if (file && (file.size === 0 || file.size > 10*1024*1024)) { this.error.set('Choose an image file up to 10 MB.');return; }
    const target=this.id();
    this.busy.set(true);this.error.set('');this.saved.set(false);
    try {
      await this.api.setCoverArt(target,file??undefined,this.url.trim()||undefined);
      if (target === this.id()) { this.open.set(false);this.saved.set(true);this.file.set(null);this.url=''; }
    } catch(e) { if(target === this.id()) this.error.set(e instanceof Error?e.message:'Could not update cover art.'); }
    finally { this.busy.set(false); }
  }
}
