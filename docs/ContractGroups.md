# Contract groups

`nccs` always emits `"groups": []` in a compiled contract manifest. Group
membership cannot be declared by a C# attribute: each group entry needs a
signature from the group's private key over the **deployed contract hash**. The
compiler does not have that key or the deployment transaction sender. Add group
entries to the generated manifest after compilation and before deployment.

The framework's `ContractGroup` type describes a group in contract code; it does
not populate the compiled manifest. Likewise, `[ContractTrust]` declares which
contracts or groups the contract trusts, rather than making the contract a
member of a group.

## Prepare a manifest for deployment

1. Compile the final contract to produce its `.nef` and `.manifest.json` files.
2. Determine the **sender account** of the deployment transaction. Calculate the
   contract hash with `Neo.SmartContract.Helper.GetContractHash(sender,
   nef.CheckSum, manifest.Name)`. Use the checksum of the final NEF and the name
   in the generated manifest. The contract's script hash is not the deployment
   contract hash.
3. Have the holder of each group's private key sign the contract hash bytes.
   Neo verifies each signature with `ContractGroup.IsValid(contractHash)`; the
   signature must be 64 bytes and use the group's secp256r1 public key.
4. Add an entry to the generated manifest's `groups` array for each group:

   ```json
   {
     "groups": [
       {
         "pubkey": "<compressed secp256r1 public key in hex>",
         "signature": "<64-byte signature encoded as base64>"
       }
     ]
   }
   ```

   Replace only the `groups` property in the generated manifest; retain its
   other fields.

5. Parse and validate the edited manifest with Neo's `ContractManifest.Parse`,
   and check that every group's `IsValid(contractHash)` returns `true`. Deploy
   the **final NEF** with this edited manifest, using the same sender account.

If the NEF, manifest name, or deployment sender changes, calculate the new hash
and obtain new group signatures. Recompiling also replaces the generated
manifest, so reapply the signed entries to the final output.
