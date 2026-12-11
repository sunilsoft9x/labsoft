import { redirectSystemPath } from '../../app/+native-intent';

describe('Google sign-in redirect', () => {
  it('is not routed as a page while the sign-in screen is open', () => {
    expect(redirectSystemPath({ path: 'in.edu.chitkara.labsoft:/oauthredirect?code=x&state=y', initial: false })).toBeNull();
    expect(redirectSystemPath({ path: '/oauthredirect?code=x', initial: false })).toBeNull();
  });
  it('opens home on a cold start and leaves other links alone', () => {
    expect(redirectSystemPath({ path: 'in.edu.chitkara.labsoft:/oauthredirect?code=x', initial: true })).toBe('/');
    expect(redirectSystemPath({ path: '/items', initial: false })).toBe('/items');
  });
});
