import { TestBed } from '@angular/core/testing';
import { signal } from '@angular/core';
import { AuthService } from '../core/auth';
import { SubsonicApi } from '../core/subsonic';
import { CoverEditor } from './cover-editor';

function setup(admin=true) {
  const api={setCoverArt:vi.fn(async()=>{})};
  TestBed.configureTestingModule({imports:[CoverEditor],providers:[{provide:AuthService,useValue:{session:signal({isAdmin:admin})}},{provide:SubsonicApi,useValue:api}]});
  const fixture=TestBed.createComponent(CoverEditor);fixture.componentRef.setInput('id','al-3');fixture.detectChanges();
  return {fixture,api,editor:fixture.componentInstance as any};
}
describe('Cover editor',()=>{
  it('shows editing only for administrators',()=>{
    const {fixture}=setup(false);expect(fixture.nativeElement.querySelector('button')).toBeNull();
  });
  it('uploads the selected file and reports success',async()=>{
    const {fixture,api,editor}=setup();editor.toggle();const file=new File(['image'],'art.png',{type:'image/png'});editor.file.set(file);
    await editor.save();fixture.detectChanges();expect(api.setCoverArt).toHaveBeenCalledWith('al-3',file,undefined);expect(fixture.nativeElement.textContent).toContain('Cover updated.');
  });
  it('submits an image URL and retains the form on errors',async()=>{
    const {fixture,api,editor}=setup();editor.toggle();editor.url=' https://example.com/cover.jpg ';api.setCoverArt.mockRejectedValueOnce(new Error('Could not fetch that image.'));
    await editor.save();fixture.detectChanges();expect(api.setCoverArt).toHaveBeenCalledWith('al-3',undefined,'https://example.com/cover.jpg');expect(fixture.nativeElement.querySelector('[role=alert]').textContent).toContain('Could not fetch');expect(editor.open()).toBe(true);
  });
  it('blocks ambiguous inputs, oversize uploads, and duplicate submissions',async()=>{
    const {api,editor}=setup();editor.file.set(new File(['x'],'cover.png'));editor.url='https://example.com/a.png';await editor.save();expect(api.setCoverArt).not.toHaveBeenCalled();
    editor.url='';editor.file.set({size:10*1024*1024+1,name:'big.png'});await editor.save();expect(api.setCoverArt).not.toHaveBeenCalled();expect(editor.error()).toContain('10 MB');
    editor.busy.set(true);await editor.save();expect(api.setCoverArt).not.toHaveBeenCalled();
  });
});
