use crate::protocol::{self,Reading};
use hidapi::{HidApi,HidDevice};
use std::time::{Duration,Instant};
#[derive(Clone,Debug)] pub struct Device {pub id:String,pub name:String,pub reading:Option<Reading>}
fn query(d:&HidDevice,req:&[u8],valid:impl Fn(&[u8])->bool,ms:u64)->Option<Vec<u8>> {
    let mut b=[0u8;256]; for _ in 0..16 { if d.read_timeout(&mut b,0).ok()?==0 {break;} }
    if d.write(req).ok()? != req.len(){return None;}
    let end=Instant::now()+Duration::from_millis(ms);
    while Instant::now()<end {let n=d.read_timeout(&mut b,100).ok()?; if valid(&b[..n]) {return Some(b[..n].to_vec());}}
    None
}
pub fn poll()->Result<Vec<Device>,String>{
    let api=HidApi::new().map_err(|e|e.to_string())?;let mut result=Vec::new();
    for i in api.device_list(){
        let (vid,pid)=(i.vendor_id(),i.product_id());
        let aula=vid==0x3554&&pid==0xfa09;
        let vxe=(vid==0x373b&&pid==0x1085)||(vid==0x3554&&matches!(pid,0xf58a|0xf58c|0xf58e|0xf58f|0xf505|0xf506));
        if !(aula||vxe)||i.usage_page()!=0xff02||i.usage()!=2 {continue;}
        let id=format!("{vid:04x}:{pid:04x}");if result.iter().any(|d:&Device|d.id==id){continue;}
        let reading=i.open_device(&api).ok().and_then(|d|if aula {
            query(&d,&protocol::aula_request(0),|b|protocol::aula(b).is_some(),1300).and_then(|b|protocol::aula(&b))
        }else{
            let online=query(&d,&protocol::vxe_request(3),|b|protocol::vxe_valid(b,3),500);
            if online.as_ref().is_some_and(|b|b[6]!=1){return None;}
            query(&d,&protocol::vxe_request(4),|b|protocol::vxe(b).is_some(),500).and_then(|b|protocol::vxe(&b))
        });
        result.push(Device{id,name:if aula{"AULA wireless keyboard"}else{"VXE Dragonfly R1 family"}.into(),reading});
    } Ok(result)
}
