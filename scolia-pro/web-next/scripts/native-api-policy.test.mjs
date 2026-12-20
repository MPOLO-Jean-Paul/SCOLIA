import {strict as assert} from 'node:assert';
import {test} from 'node:test';
import {isNativeApiRequest} from '../lib/native-api-policy.ts';

test('seules les routes du client natif sont exposées', () => {
  for (const path of ['/api/login', '/api/learner-search', '/api/logout', '/api/learner-registry', '/api/registry-export', '/api/registry-import',
    '/api/pointage-context', '/api/staff-location-check', '/api/staff-sign', '/api/staff-geofence-configure'])
    assert.equal(isNativeApiRequest('POST', path), true);
  assert.equal(isNativeApiRequest('GET','/api/health'), true);
  assert.equal(isNativeApiRequest('HEAD','/api/health'), true);
  for (const [method,path] of [
    ['GET','/'], ['GET','/apprenants'], ['GET','/api/exports/apprenants'],
    ['POST','/api/platform-login'], ['POST','/api/account-status'],
    ['POST','/api/institution-setup'], ['POST','/api/staff-update'], ['POST','/api/staff-justify'], ['POST','/api/payment-collect'],
    ['GET','/api/login'], ['GET','/api/registry-import'], ['POST','/api/registry-import/extra'], ['POST','/api/login/extra'],
    ['POST','/api/health'],
  ]) assert.equal(isNativeApiRequest(method,path), false, method + ' ' + path);
});
