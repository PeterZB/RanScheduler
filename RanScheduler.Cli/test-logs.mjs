import * as grpc from '@grpc/grpc-js';
import * as protoLoader from '@grpc/proto-loader';
import * as path from 'path';
import { fileURLToPath } from 'url';
import { existsSync } from 'fs';

function resolveProtoPath() {
  const candidates = [
    path.resolve(path.dirname(fileURLToPath(import.meta.url)), 'proto/admin.proto'),
    path.resolve(process.cwd(), 'proto/admin.proto'),
  ];
  for (const p of candidates) {
    if (existsSync(p)) return p;
  }
  throw new Error('admin.proto not found');
}

const PROTO_PATH = resolveProtoPath();
const packageDefinition = protoLoader.loadSync(PROTO_PATH, {
  keepCase: true, longs: String, enums: String, defaults: true, oneofs: true
});
const protoDescriptor = grpc.loadPackageDefinition(packageDefinition);
const adminProto = protoDescriptor.ranscheduler.admin;

const client = new adminProto.AdminService('localhost:6001', grpc.credentials.createInsecure());

function call(method, request) {
  return new Promise((resolve, reject) => {
    client[method](request, (err, response) => {
      if (err) reject(err);
      else resolve(response);
    });
  });
}

async function test() {
  try {
    console.log('=== Testing streamLogs (5 seconds) ===');
    const stream = client.streamLogs({ logLevel: 'All', tailLines: 20 });
    stream.on('data', (entry) => {
      console.log(`[${entry.level}] ${entry.message}`);
    });
    stream.on('error', (err) => {
      console.error('Stream error:', err.message);
    });
    
    await new Promise((resolve) => setTimeout(resolve, 5000));
    stream.cancel();
    console.log('=== Stream test complete ===');
  } catch (err) {
    console.error('Error:', err.message);
  } finally {
    grpc.closeClient(client);
  }
}

test();
