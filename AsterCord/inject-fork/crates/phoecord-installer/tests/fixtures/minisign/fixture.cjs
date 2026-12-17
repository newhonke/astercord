// Deterministic throwaway test keys only.
const crypto = require("node:crypto");
const [seed, data, comment] = process.argv.slice(1);
const key = crypto.createPrivateKey({
    type:"pkcs8", format:"der",
    key:Buffer.concat([Buffer.from("302e020100300506032b657004220420","hex"), Buffer.alloc(32,Number(seed))])
});
const record = (alg, bytes) => Buffer.concat([Buffer.from(alg), Buffer.alloc(8,Number(seed)), bytes]).toString("base64");
if (comment === "public") {
    const pub = crypto.createPublicKey(key).export({type:"spki", format:"der"}).subarray(-32);
    console.log("untrusted comment: test key\n"+record("Ed",pub));
} else {
    const hash = crypto.createHash("blake2b512").update(Buffer.from(data,"base64")).digest();
    const sig = crypto.sign(null,hash,key);
    const globalSig = crypto.sign(null,Buffer.concat([sig,Buffer.from(comment)]),key);
    console.log("untrusted comment: test signature\n"+record("ED",sig)+"\ntrusted comment: "+comment+"\n"+globalSig.toString("base64"));
}
