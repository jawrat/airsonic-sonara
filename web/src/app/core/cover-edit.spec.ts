import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { AuthService } from './auth';
import { SubsonicApi } from './subsonic';

describe('Cover editing transport',()=>{
  it('authenticates before multipart parsing and refreshes all cover URLs only after success',async()=>{
    TestBed.configureTestingModule({providers:[provideHttpClient(),provideHttpClientTesting()]});
    TestBed.inject(AuthService).session.set({username:'admin',token:'t',salt:'s',isAdmin:true});
    const api=TestBed.inject(SubsonicApi),http=TestBed.inject(HttpTestingController);
    const before=api.coverArtUrl('al-3',300);const pending=api.setCoverArt('al-3',undefined,'https://example.com/image.png');
    const request=http.expectOne(r=>r.url==='/rest/setCoverArt');expect(request.request.method).toBe('POST');expect(request.request.params.get('u')).toBe('admin');
    expect(request.request.body.get('id')).toBe('al-3');expect(request.request.body.get('url')).toBe('https://example.com/image.png');
    request.flush({'subsonic-response':{status:'ok'}});await pending;expect(api.coverArtUrl('al-3',300)).not.toBe(before);
    const after=api.coverArtUrl('al-3',300);const failed=api.setCoverArt('al-3',new File(['bad'],'bad.png'));const failure=expect(failed).rejects.toThrow('Invalid image');
    http.expectOne(r=>r.url==='/rest/setCoverArt').flush({'subsonic-response':{status:'failed',error:{code:0,message:'Invalid image'}}});await failure;expect(api.coverArtUrl('al-3',300)).toBe(after);http.verify();
  });
});
